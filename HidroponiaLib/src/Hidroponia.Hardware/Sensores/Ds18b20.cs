using System.Globalization;
using Hidroponia.Dominio;
using Hidroponia.Hardware.Buses;

namespace Hidroponia.Hardware.Sensores;

/// <summary>Sensor digital de temperatura DS18B20 por 1-Wire (−55 a 125 °C, ±0.5 °C).
/// Conexión: VDD → 3.3 V, GND → GND, DQ → GPIO4 con resistencia de 4.7 kΩ a 3.3 V.
/// Varios DS18B20 pueden ir en el mismo cable: usa <see cref="Detectar"/>.</summary>
public sealed class Ds18b20 : ISensor
{
    public const string Familia = "28";
    private const int ValorDeArranque = 85000;   // lo que devuelve antes de su primera conversión

    private readonly IBusOneWire _bus;
    private readonly Magnitud _magnitud;
    private readonly Func<DateTime> _reloj;

    public string Id { get; }
    public string Modelo => "DS18B20";
    public IReadOnlyList<Magnitud> Magnitudes { get; }

    public Ds18b20(IBusOneWire bus, string id, Magnitud magnitud = Magnitud.TemperaturaAgua, Func<DateTime>? reloj = null)
    {
        if (magnitud is not (Magnitud.TemperaturaAgua or Magnitud.TemperaturaAire))
            throw new ArgumentException("El DS18B20 solo mide temperatura.", nameof(magnitud));
        _bus = bus;
        Id = id;
        _magnitud = magnitud;
        _reloj = reloj ?? (() => DateTime.Now);
        Magnitudes = new[] { magnitud };
    }

    /// <summary>Crea un objeto por cada DS18B20 conectado al bus.</summary>
    public static IReadOnlyList<Ds18b20> Detectar(IBusOneWire bus, Magnitud magnitud = Magnitud.TemperaturaAgua)
        => bus.ListarDispositivos(Familia).Select(id => new Ds18b20(bus, id, magnitud)).ToList();

    public double LeerTemperatura() => Interpretar(_bus.LeerDatos(Id));

    public IReadOnlyList<Medicion> Leer()
        => new[] { new Medicion(_magnitud, LeerTemperatura(), _reloj(), $"{Modelo} {Id}") };

    /// <summary>Interpreta el formato del kernel:
    /// <c>72 01 4b 46 7f ff 0e 10 57 : crc=57 YES</c> /
    /// <c>72 01 4b 46 7f ff 0e 10 57 t=23125</c> → 23.125 °C.</summary>
    public static double Interpretar(string datos)
    {
        var lineas = datos.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lineas.Length < 2) throw new SensorException("Respuesta incompleta del DS18B20.");
        if (!lineas[0].EndsWith("YES", StringComparison.Ordinal))
            throw new SensorException("El DS18B20 respondió con CRC inválido (ruido o cable flojo).");

        int i = lineas[1].IndexOf("t=", StringComparison.Ordinal);
        if (i < 0 || !int.TryParse(lineas[1][(i + 2)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int milesimas))
            throw new SensorException("No se encontró la temperatura en la respuesta del DS18B20.");
        if (milesimas == ValorDeArranque)
            throw new SensorException("El DS18B20 devolvió 85 °C (valor de arranque); lectura descartada.");

        double t = milesimas / 1000.0;
        if (t < -55 || t > 125) throw new SensorException($"Temperatura fuera del rango del DS18B20: {t} °C.");
        return t;
    }
}
