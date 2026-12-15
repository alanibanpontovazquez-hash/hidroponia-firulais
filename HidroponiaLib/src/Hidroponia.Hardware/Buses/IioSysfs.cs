namespace Hidroponia.Hardware.Buses;

/// <summary>Lectura de un dispositivo IIO desde /sys/bus/iio/devices/iio:deviceN.
/// Se usa con el DHT22 a través del driver "dht11" del kernel, que también maneja el
/// DHT22: agregar en /boot/firmware/config.txt la línea
/// <c>dtoverlay=dht11,gpiopin=23</c> y reiniciar.</summary>
public sealed class IioSysfs : IFuenteIio
{
    public const string RaizPorDefecto = "/sys/bus/iio/devices";
    private readonly string _ruta;

    public IioSysfs(int dispositivo = 0, string raiz = RaizPorDefecto)
        => _ruta = Path.Combine(raiz, $"iio:device{dispositivo}");

    public bool Disponible => Directory.Exists(_ruta);

    public string Leer(string canal)
    {
        try
        {
            return File.ReadAllText(Path.Combine(_ruta, canal)).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // El driver devuelve error de E/S cuando la trama del sensor llega mal; es normal de vez en cuando.
            throw new SensorException($"El dispositivo IIO no respondió al leer {canal}.", ex);
        }
    }
}
