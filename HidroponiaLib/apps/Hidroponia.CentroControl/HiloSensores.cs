using Hidroponia.Dominio;
using Hidroponia.Hardware;
using Hidroponia.Hardware.Sensores;

namespace Hidroponia.CentroControl;

/// <summary>HILO 1 · Lectura de sensores (cada 3 s).
/// Es el único hilo que habla con el bus 1-Wire (DS18B20), el driver IIO (DHT22) y el bus I2C
/// (BH1750 y ADS1115), así que nunca hay dos lecturas cruzadas en el mismo bus.
/// Cada vuelta produce una LecturaSensores inmutable y la manda al motor de reglas por un canal
/// acotado. Si el motor se atrasa, el canal descarta la lectura más vieja: este hilo no espera.</summary>
public sealed class HiloSensores : HiloBase
{
    public static readonly TimeSpan Periodo = TimeSpan.FromSeconds(3);
    private const int SegundosReconectar = 30;
    private const int FallasParaReconectar = 5;

    private readonly EntradasRack _hw;
    private readonly List<Ds18b20> _sondas = new();
    private Dht22? _dht;
    private Bh1750? _bh;
    private SensorNivelAgua? _nivel;
    private DateTime _ultimaConexion = DateTime.MinValue;
    private int _fallasAgua, _fallasAire, _fallasLuz, _fallasNivel;

    public HiloSensores(EstadoCompartido estado, EntradasRack hw)
        : base(estado, "1-sensores", "Lee DS18B20, DHT22, BH1750 y HW-038/ADS1115 cada 3 s", 20)
        => _hw = hw;

    protected override void Vuelta()
    {
        var inicio = DateTime.Now;
        if ((inicio - _ultimaConexion).TotalSeconds >= SegundosReconectar)
        {
            Conectar();
            _ultimaConexion = inicio;
        }

        var valores = new Dictionary<Magnitud, double>();
        var errores = new Dictionary<Magnitud, string>();
        void Leer(ISensor? s, params Magnitud[] mags)
        {
            if (s is null) { foreach (var m in mags) errores[m] = "Sensor no detectado"; return; }
            if (s.IntentarLeer(out var ms, out var err)) foreach (var m in ms) valores[m.Magnitud] = m.Valor;
            else foreach (var m in mags) errores[m] = err ?? "Error de lectura";
        }
        Leer(_sondas.FirstOrDefault(), Magnitud.TemperaturaAgua);
        Leer(_dht, Magnitud.TemperaturaAire, Magnitud.HumedadAire);
        Leer(_bh, Magnitud.Luminosidad);

        // Fallas seguidas de un sensor que SÍ está conectado
        _fallasAgua = _sondas.Count > 0 && errores.ContainsKey(Magnitud.TemperaturaAgua) ? _fallasAgua + 1 : 0;
        _fallasAire = _dht is not null && errores.ContainsKey(Magnitud.TemperaturaAire) ? _fallasAire + 1 : 0;
        _fallasLuz = _bh is not null && errores.ContainsKey(Magnitud.Luminosidad) ? _fallasLuz + 1 : 0;
        if (_bh is not null && _fallasLuz >= FallasParaReconectar)
        {
            Estado.Anotar("sensor", "El BH1750 dejó de responder: se vuelve a iniciar");
            _bh = null; _fallasLuz = 0; _ultimaConexion = DateTime.MinValue;
        }

        double? volts = null;
        string? errorNivel = null;
        if (_nivel is null) errorNivel = "Sensor no detectado (ADS1115 en 0x48)";
        else
        {
            try { volts = _nivel.LeerVoltaje(); _fallasNivel = 0; }
            catch (SensorException ex)
            {
                errorNivel = ex.Message;
                if (++_fallasNivel >= FallasParaReconectar) { _nivel = null; _fallasNivel = 0; }
            }
        }

        var lectura = new LecturaSensores(inicio, valores, errores, volts, errorNivel,
            _sondas.Count > 0, _dht is not null, _bh is not null, _nivel is not null,
            _fallasAgua, _fallasAire, _fallasLuz);

        Estado.Publicar(lectura);                          // para la web (lectura cruda)
        Estado.CanalLecturas.Writer.TryWrite(lectura);     // para el motor de reglas; nunca bloquea

        Dormir(Periodo - (DateTime.Now - inicio));          // periodo fijo aunque leer tarde un poco
    }

    /// <summary>Conecta los sensores que falten (al inicio y cada 30 s).</summary>
    private void Conectar()
    {
        if (_sondas.Count == 0)
        {
            _sondas.AddRange(Ds18b20.Detectar(_hw.OneWire));
            if (_sondas.Count > 0) Estado.Anotar("sensor", $"DS18B20 conectado: {_sondas[0].Id}");
        }
        if (_dht is null && _hw.Iio is { Disponible: true })
        {
            _dht = new Dht22(_hw.Iio);
            Estado.Anotar("sensor", "DHT22 conectado");
        }
        if (_bh is null)
        {
            try
            {
                var nuevo = _hw.CrearBh1750();
                nuevo.LeerLux();
                _bh = nuevo;
                Estado.Anotar("sensor", "BH1750 conectado (0x23)");
            }
            catch (SensorException) { /* se vuelve a intentar en 30 s */ }
        }
        if (_nivel is null)
        {
            try
            {
                var nuevo = _hw.CrearNivel();
                nuevo.LeerVoltaje();
                _nivel = nuevo;
                Estado.Anotar("sensor", "Nivel de agua HW-038 + ADS1115 conectado (0x48)");
            }
            catch (SensorException) { /* todavía no está conectado */ }
        }
    }

    protected override void AlTerminar()
    {
        Estado.CanalLecturas.Writer.TryComplete();
        _nivel?.Dispose();
    }
}
