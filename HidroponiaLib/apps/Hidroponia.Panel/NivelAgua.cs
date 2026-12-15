// Sensor de nivel de agua HW-038 leído con el convertidor ADS1115 (I2C 0x48, canal A0).
// Conexión: HW-038  S → A0 del ADS1115 · + → pin 18 (GPIO24) · − → pin 20 (GND)
//           ADS1115 VDD → 3.3 V · GND → GND · SCL → pin 5 · SDA → pin 3 · ADDR → GND (0x48)
// El HW-038 se alimenta desde GPIO24 SOLO mientras se mide (≈0.2 s): así las pistas
// casi no tienen corriente y no se corroen con el agua.

using Hidroponia.Hardware;
using Hidroponia.Hardware.Buses;

/// <summary>Lectura de voltaje del HW-038 a través del ADS1115.</summary>
public sealed class SensorNivelAgua : IDisposable
{
    public const int Direccion = 0x48;
    private const double VoltsPorCuenta = 4.096 / 32768;   // rango ±4.096 V del ADS1115

    private readonly IDispositivoI2c? _ads;
    private readonly ISalidaDigital? _alimentacion;
    private readonly Func<double>? _simulado;

    public SensorNivelAgua(IDispositivoI2c ads, ISalidaDigital? alimentacion)
    {
        _ads = ads;
        _alimentacion = alimentacion;
    }

    /// <summary>Versión simulada (sin hardware): devuelve el voltaje que dé la función.</summary>
    public SensorNivelAgua(Func<double> voltaje) => _simulado = voltaje;

    /// <summary>Enciende el sensor, promedia 5 lecturas de A0 y lo apaga. Devuelve volts.</summary>
    public double LeerVoltaje()
    {
        if (_simulado is not null) return Math.Round(_simulado(), 3);
        _alimentacion?.Escribir(true);
        try
        {
            Thread.Sleep(150);                 // el sensor se estabiliza
            double suma = 0;
            for (int i = 0; i < 5; i++) suma += LeerA0();
            return Math.Round(suma / 5, 3);
        }
        finally
        {
            _alimentacion?.Escribir(false);
        }
    }

    private double LeerA0()
    {
        // Registro de configuración (0x01): iniciar conversión, AIN0 contra GND,
        // ±4.096 V, disparo único, 128 muestras/s  →  0xC3 0x83
        _ads!.Escribir(new byte[] { 0x01, 0xC3, 0x83 });
        Thread.Sleep(12);                      // a 128 muestras/s tarda ~8 ms
        _ads.Escribir(new byte[] { 0x00 });    // apuntar al registro de conversión
        Span<byte> b = stackalloc byte[2];
        _ads.Leer(b);
        short crudo = (short)((b[0] << 8) | b[1]);
        return Math.Max(0, (int)crudo) * VoltsPorCuenta;
    }

    /// <summary>Convierte volts en % usando la calibración (seco = 0 %, lleno = 100 %).</summary>
    public static double Porcentaje(double volts, double seco, double lleno)
    {
        if (lleno - seco < 0.05) return volts > seco ? 100 : 0;
        return Math.Round(Math.Clamp((volts - seco) * 100 / (lleno - seco), 0, 100), 0);
    }

    public void Dispose()
    {
        try { _alimentacion?.Escribir(false); } catch (ObjectDisposedException) { }
        // El dispositivo I2C y la salida los libera la PlacaRaspberry al final.
    }
}

/// <summary>Protección de la bomba: si el nivel baja del mínimo se bloquea la bomba
/// y no se desbloquea hasta que el nivel vuelva al inicio del rango ideal (histéresis,
/// para que no prenda y apague cuando el nivel está justo en el límite).</summary>
public sealed class ProteccionBomba
{
    public bool Bloqueada { get; private set; }

    public void Actualizar(double? porcentaje, double minimo, double idealMin)
    {
        if (porcentaje is null) { Bloqueada = false; return; }   // sin sensor: no se bloquea
        if (!Bloqueada && porcentaje < minimo) Bloqueada = true;
        else if (Bloqueada && porcentaje >= idealMin) Bloqueada = false;
    }
}
