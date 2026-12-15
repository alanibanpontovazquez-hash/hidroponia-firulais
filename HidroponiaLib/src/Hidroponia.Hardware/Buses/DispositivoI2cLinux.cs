using System.Device.I2c;

namespace Hidroponia.Hardware.Buses;

/// <summary>I2C real usando System.Device.I2c. Requiere activar la interfaz:
/// <c>sudo raspi-config nonint do_i2c 0</c>. En la Raspberry Pi el bus 1 usa
/// SDA = GPIO2 (pin 3) y SCL = GPIO3 (pin 5).</summary>
public sealed class DispositivoI2cLinux : IDispositivoI2c
{
    private readonly I2cDevice _dispositivo;
    public int Bus { get; }
    public int Direccion { get; }

    public DispositivoI2cLinux(int bus, int direccion)
    {
        Bus = bus;
        Direccion = direccion;
        try
        {
            _dispositivo = I2cDevice.Create(new I2cConnectionSettings(bus, direccion));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new SensorException($"No se pudo abrir el bus I2C {bus}. ¿Está activado I2C?", ex);
        }
    }

    public void Escribir(ReadOnlySpan<byte> datos)
    {
        try { _dispositivo.Write(datos); }
        catch (IOException ex) { throw new SensorException($"Sin respuesta del dispositivo I2C 0x{Direccion:X2}.", ex); }
    }

    public void Leer(Span<byte> destino)
    {
        try { _dispositivo.Read(destino); }
        catch (IOException ex) { throw new SensorException($"Sin respuesta del dispositivo I2C 0x{Direccion:X2}.", ex); }
    }

    public void Dispose() => _dispositivo.Dispose();
}
