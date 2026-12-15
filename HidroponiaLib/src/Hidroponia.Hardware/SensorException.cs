namespace Hidroponia.Hardware;

/// <summary>Error de lectura o comunicación con un dispositivo. Los drivers convierten
/// los errores del sistema (IOException, etc.) en esta excepción para que quien usa la
/// librería maneje un solo tipo de error.</summary>
public sealed class SensorException : Exception
{
    public SensorException(string mensaje, Exception? causa = null) : base(mensaje, causa) { }
}
