namespace Hidroponia.ControlRack;

/// <summary>Tiempos y umbrales del control.</summary>
public sealed record Config(TimeSpan Riego, TimeSpan Pausa, double NivelMinimo, double NivelIdealMin,
                            double LuxEncender, double LuxApagar, double TempEncender, double TempApagar,
                            int HoraEncendido, int HoraApagado)
{
    /// <summary>Uso normal: riego NFT intermitente de 15 min cada hora.</summary>
    public static readonly Config Normal = new(TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(45), 20, 40, 8000, 12000, 26, 24, 6, 22);
    /// <summary>Demostración: mismos umbrales, tiempos cortos.</summary>
    public static readonly Config Demo = Normal with { Riego = TimeSpan.FromSeconds(15), Pausa = TimeSpan.FromSeconds(30), HoraEncendido = 0, HoraApagado = 24 };
    public bool EnFotoperiodo(DateTime t) => t.Hour >= HoraEncendido && t.Hour < HoraApagado;
}

/// <summary>Foto inmutable del rack para la web y la consola.</summary>
public sealed record FotoRack(string Bomba, string Luz, string Ventilacion, bool Paro, bool? LuzManual, bool Simulado,
                              double? TempAgua, double? TempAire, double? Humedad, double? Lux, double? Nivel,
                              DateTime UltimaLectura, IReadOnlyList<string> Eventos);

/// <summary>Estado compartido por los 3 hilos (como la clase Puerta): todo dentro de lock.</summary>
public sealed class Rack
{
    private readonly object _c = new();
    private readonly List<string> _eventos = new();
    private string _bomba = "REPOSO", _luz = "APAGADA", _vent = "APAGADA";
    private bool _paro, _riegoManual; private bool? _luzManual;
    private double? _tAgua, _tAire, _hum, _lux, _nivel; private DateTime _lectura;
    public bool Simulado { get; }
    public Rack(bool simulado) => Simulado = simulado;

    public void ActualizarSensores(double? tAgua, double? tAire, double? hum, double? lux, double? nivel)
    { lock (_c) { _tAgua = tAgua; _tAire = tAire; _hum = hum; _lux = lux; _nivel = nivel; _lectura = DateTime.Now; } }

    public void Estados(string bomba, string luz, string vent)
    {
        string? cambio = null;
        lock (_c)
        {
            if (bomba != _bomba) cambio = $"Bomba {bomba}";
            else if (luz != _luz) cambio = $"Lámparas {luz}";
            else if (vent != _vent) cambio = $"Ventilación {vent}";
            _bomba = bomba; _luz = luz; _vent = vent;
        }
        if (cambio is not null) Evento(cambio);
    }

    public void Orden(string o)
    {
        lock (_c)
        {
            switch (o)
            {
                case "paro": _paro = !_paro; break;
                case "regar": _riegoManual = true; break;
                case "luz": _luzManual = _luzManual switch { null => true, true => false, false => null }; break;
            }
        }
        Evento(o switch
        {
            "paro" => Foto().Paro ? "PARO de emergencia: relevadores apagados" : "Reanudar: vuelve el control automático",
            "regar" => "Orden manual: regar ahora",
            _ => $"Lámparas: {(Foto().LuzManual switch { true => "manual encendidas", false => "manual apagadas", _ => "automático" })}"
        });
    }

    /// <summary>Lee y borra la petición de riego manual (se consume una sola vez, como en la puerta).</summary>
    public bool TomarRiegoManual() { lock (_c) { var v = _riegoManual; _riegoManual = false; return v; } }

    public void Evento(string texto)
    { lock (_c) { _eventos.Insert(0, $"{DateTime.Now:HH:mm:ss} {texto}"); if (_eventos.Count > 9) _eventos.RemoveAt(9); } }

    public FotoRack Foto()
    {
        lock (_c) return new FotoRack(_bomba, _luz, _vent, _paro, _luzManual, Simulado,
                                      _tAgua, _tAire, _hum, _lux, _nivel, _lectura, _eventos.ToArray());
    }
}

/// <summary>Valores de los sensores en modo --simulado. El hilo de control lo avanza;
/// el de sensores lo lee. Son números sueltos de 64 bits: se protegen con lock.</summary>
public sealed class Simulador
{
    private readonly object _c = new();
    private double _tAgua = 21, _tAire = 22, _hum = 62, _lux = 15000, _nivel = 85, _objAire = 22, _objLux = 15000;
    public double TempAgua { get { lock (_c) return _tAgua; } }
    public double TempAire { get { lock (_c) return _tAire; } }
    public double Humedad { get { lock (_c) return _hum; } }
    public double Lux { get { lock (_c) return _lux; } }
    /// <summary>Voltaje que daría el HW-038 con la calibración 0.05 V (seco) a 1.50 V (lleno).</summary>
    public double VoltsNivel { get { lock (_c) return 0.05 + _nivel / 100 * 1.45; } }

    public void Escenario(string e, Rack r)
    {
        lock (_c)
            switch (e)
            {
                case "calor": _objAire = 30; break;
                case "nivel": _nivel = 18; break;                      // fuga o tanque vacío
                case "noche": _objLux = 3000; break;                   // nublado
                case "normal": _objAire = 22; _objLux = 15000; _nivel = 85; break;
            }
        r.Evento($"Simulación: escenario «{e}»");
    }

    /// <summary>Cada 200 ms: el aire y la luz se acercan a su objetivo y el tanque baja al regar.</summary>
    public void Avanzar(bool regando)
    {
        lock (_c)
        {
            _tAire += Math.Clamp(_objAire - _tAire, -0.12, 0.12);
            _hum = Math.Clamp(62 - (_tAire - 22) * 1.5, 40, 90);
            _lux += Math.Clamp(_objLux - _lux, -600, 600);
            if (regando) _nivel = Math.Max(0, _nivel - 0.15);
        }
    }
}
