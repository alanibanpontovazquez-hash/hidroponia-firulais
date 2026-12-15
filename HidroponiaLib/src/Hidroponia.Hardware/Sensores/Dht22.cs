using System.Globalization;
using Hidroponia.Dominio;
using Hidroponia.Hardware.Buses;

namespace Hidroponia.Hardware.Sensores;

/// <summary>Sensor de temperatura (−40 a 80 °C, ±0.5 °C) y humedad del aire
/// (0 a 100 %, ±2–5 %) DHT22 / AM2302.
/// El protocolo del DHT22 exige tiempos de microsegundos que un programa .NET en Linux no
/// garantiza, por eso este driver usa el driver "dht11" del kernel (que también maneja el
/// DHT22) a través de IIO. Conexión: VCC → 3.3 V, GND → GND, DATA → GPIO23 (pin 16) con
/// resistencia de 10 kΩ a 3.3 V (los módulos de 3 pines ya la traen).</summary>
public sealed class Dht22 : ISensor
{
    /// <summary>El DHT22 no debe consultarse más de una vez cada 2 s.</summary>
    public static readonly TimeSpan IntervaloMinimo = TimeSpan.FromSeconds(2);

    private readonly IFuenteIio _fuente;
    private readonly int _reintentos;
    private readonly Func<DateTime> _reloj;
    private readonly Action<int> _esperar;
    private (double Temperatura, double Humedad, DateTime Fecha)? _ultima;

    public string Id { get; }
    public string Modelo => "DHT22";
    public IReadOnlyList<Magnitud> Magnitudes { get; } = new[] { Magnitud.TemperaturaAire, Magnitud.HumedadAire };

    public Dht22(IFuenteIio fuente, string id = "gpio23", int reintentos = 3,
                 Func<DateTime>? reloj = null, Action<int>? esperar = null)
    {
        if (reintentos < 0) throw new ArgumentOutOfRangeException(nameof(reintentos));
        _fuente = fuente;
        Id = id;
        _reintentos = reintentos;
        _reloj = reloj ?? (() => DateTime.Now);
        _esperar = esperar ?? Thread.Sleep;
    }

    public IReadOnlyList<Medicion> Leer()
    {
        // Si la última lectura es reciente, se reutiliza para respetar el intervalo mínimo.
        if (_ultima is { } previa && _reloj() - previa.Fecha < IntervaloMinimo)
            return Crear(previa.Temperatura, previa.Humedad, previa.Fecha);

        Exception? ultimoError = null;
        for (int intento = 0; intento <= _reintentos; intento++)
        {
            try
            {
                double t = LeerCanal("in_temp_input") / 1000.0;            // milésimas de °C
                double h = LeerCanal("in_humidityrelative_input") / 1000.0; // milésimas de %
                if (t < -40 || t > 80) throw new SensorException($"Temperatura fuera de rango del DHT22: {t} °C.");
                if (h < 0 || h > 100) throw new SensorException($"Humedad fuera de rango del DHT22: {h} %.");

                var ahora = _reloj();
                _ultima = (t, h, ahora);
                return Crear(t, h, ahora);
            }
            catch (SensorException ex)
            {
                ultimoError = ex;
                if (intento < _reintentos) _esperar(500);
            }
        }
        throw new SensorException($"El DHT22 no respondió después de {_reintentos + 1} intentos.", ultimoError);
    }

    private int LeerCanal(string canal)
    {
        string texto = _fuente.Leer(canal);
        if (!int.TryParse(texto, NumberStyles.Integer, CultureInfo.InvariantCulture, out int valor))
            throw new SensorException($"Valor inesperado del DHT22 en {canal}: '{texto}'.");
        return valor;
    }

    private Medicion[] Crear(double t, double h, DateTime fecha) => new[]
    {
        new Medicion(Magnitud.TemperaturaAire, Math.Round(t, 1), fecha, $"{Modelo} {Id}"),
        new Medicion(Magnitud.HumedadAire, Math.Round(h, 1), fecha, $"{Modelo} {Id}")
    };
}
