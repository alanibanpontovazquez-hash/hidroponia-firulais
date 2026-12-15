namespace Hidroponia.Hardware.Buses;

/// <summary>Un dispositivo en el bus I2C, identificado por su dirección de 7 bits.</summary>
public interface IDispositivoI2c : IDisposable
{
    int Bus { get; }
    int Direccion { get; }
    void Escribir(ReadOnlySpan<byte> datos);
    void Leer(Span<byte> destino);
}
