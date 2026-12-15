using Hidroponia.Dominio;
using Hidroponia.Hardware.Buses;

namespace Hidroponia.Hardware.Sensores;

public enum ModoBh1750 : byte
{
    /// <summary>1 lx de resolución, 120 ms por medición. Recomendado.</summary>
    AltaResolucionContinua = 0x10,
    /// <summary>0.5 lx de resolución, 120 ms por medición.</summary>
    AltaResolucion2Continua = 0x11,
    /// <summary>4 lx de resolución, 16 ms por medición.</summary>
    BajaResolucionContinua = 0x13
}

/// <summary>Sensor de luz ambiental BH1750 por I2C (1 a 65535 lx).
/// Conexión: VCC → 3.3 V, GND → GND, SDA → GPIO2 (pin 3), SCL → GPIO3 (pin 5),
/// ADDR → GND (dirección 0x23) o a 3.3 V (0x5C).</summary>
public sealed class Bh1750 : ISensor, IDisposable
{
    public const int DireccionAddrBajo = 0x23;
    public const int DireccionAddrAlto = 0x5C;
    private const byte ComandoEncender = 0x01;

    private readonly IDispositivoI2c _dispositivo;
    private readonly ModoBh1750 _modo;
    private readonly Func<DateTime> _reloj;
    private readonly Action<int> _esperar;
    private readonly DateTime _listoDesde;

    public string Id => $"i2c-{_dispositivo.Bus}-0x{_dispositivo.Direccion:X2}";
    public string Modelo => "BH1750";
    public IReadOnlyList<Magnitud> Magnitudes { get; } = new[] { Magnitud.Luminosidad };

    /// <param name="dispositivo">El sensor se vuelve dueño del dispositivo I2C y lo libera en Dispose.</param>
    /// <param name="modo">Resolución de la medición.</param>
    /// <param name="reloj">Fuente de la hora (se reemplaza en las pruebas).</param>
    /// <param name="esperar">Pausa en milisegundos (se reemplaza en las pruebas).</param>
    public Bh1750(IDispositivoI2c dispositivo, ModoBh1750 modo = ModoBh1750.AltaResolucionContinua,
                  Func<DateTime>? reloj = null, Action<int>? esperar = null)
    {
        _dispositivo = dispositivo;
        _modo = modo;
        _reloj = reloj ?? (() => DateTime.Now);
        _esperar = esperar ?? Thread.Sleep;

        _dispositivo.Escribir(new[] { ComandoEncender });
        _dispositivo.Escribir(new[] { (byte)modo });
        // La hoja de datos indica hasta 180 ms (alta resolución) o 24 ms (baja) para la primera medición.
        _listoDesde = _reloj().AddMilliseconds(modo == ModoBh1750.BajaResolucionContinua ? 24 : 180);
    }

    public double LeerLux()
    {
        double faltan = (_listoDesde - _reloj()).TotalMilliseconds;
        if (faltan > 0) _esperar((int)Math.Ceiling(faltan));

        Span<byte> datos = stackalloc byte[2];
        _dispositivo.Leer(datos);
        return Convertir(datos[0], datos[1], _modo);
    }

    public IReadOnlyList<Medicion> Leer()
        => new[] { new Medicion(Magnitud.Luminosidad, LeerLux(), _reloj(), $"{Modelo} {Id}") };

    /// <summary>lux = valor de 16 bits / 1.2 (y / 2 en el modo de 0.5 lx).</summary>
    public static double Convertir(byte alto, byte bajo, ModoBh1750 modo)
    {
        int crudo = (alto << 8) | bajo;
        double lux = crudo / 1.2;
        if (modo == ModoBh1750.AltaResolucion2Continua) lux /= 2;
        return Math.Round(lux, 1);
    }

    public void Dispose() => _dispositivo.Dispose();
}
