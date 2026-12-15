using Hidroponia.Dominio;

namespace Hidroponia.Hardware.Sensores;

/// <summary>Contrato común de todos los sensores. El resto del sistema solo conoce esta
/// interfaz, así que cambiar o agregar un sensor no obliga a cambiar el controlador.</summary>
public interface ISensor
{
    /// <summary>Identificador único (por ejemplo "28-0123456789ab" o "i2c-1-0x23").</summary>
    string Id { get; }

    /// <summary>Modelo del componente ("DS18B20", "DHT22", "BH1750").</summary>
    string Modelo { get; }

    /// <summary>Magnitudes que entrega en cada lectura.</summary>
    IReadOnlyList<Magnitud> Magnitudes { get; }

    /// <summary>Lee el sensor. Lanza <see cref="SensorException"/> si falla.</summary>
    IReadOnlyList<Medicion> Leer();
}

public static class SensorExtensiones
{
    /// <summary>Lee sin lanzar excepción: útil en el ciclo principal, donde un sensor
    /// desconectado no debe detener a los demás.</summary>
    public static bool IntentarLeer(this ISensor sensor, out IReadOnlyList<Medicion> mediciones, out string? error)
    {
        try
        {
            mediciones = sensor.Leer();
            error = null;
            return true;
        }
        catch (SensorException ex)
        {
            mediciones = Array.Empty<Medicion>();
            error = $"{sensor.Modelo} {sensor.Id}: {ex.Message}";
            return false;
        }
    }
}
