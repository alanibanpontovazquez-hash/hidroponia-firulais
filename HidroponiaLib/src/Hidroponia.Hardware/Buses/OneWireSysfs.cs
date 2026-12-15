namespace Hidroponia.Hardware.Buses;

/// <summary>1-Wire a través del driver del kernel de Linux (w1-gpio). Requiere activar
/// la interfaz: <c>sudo raspi-config nonint do_onewire 0</c> (GPIO4 por defecto).</summary>
public sealed class OneWireSysfs : IBusOneWire
{
    public const string RutaPorDefecto = "/sys/bus/w1/devices";
    private readonly string _ruta;

    public OneWireSysfs(string ruta = RutaPorDefecto) => _ruta = ruta;

    public IReadOnlyList<string> ListarDispositivos(string familia)
    {
        if (!Directory.Exists(_ruta)) return Array.Empty<string>();
        return Directory.GetDirectories(_ruta, familia + "-*")
                        .Select(Path.GetFileName)
                        .OfType<string>()
                        .OrderBy(x => x, StringComparer.Ordinal)
                        .ToList();
    }

    public string LeerDatos(string idDispositivo)
    {
        try
        {
            return File.ReadAllText(Path.Combine(_ruta, idDispositivo, "w1_slave"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SensorException($"No se pudo leer el dispositivo 1-Wire {idDispositivo}. ¿Está conectado?", ex);
        }
    }
}
