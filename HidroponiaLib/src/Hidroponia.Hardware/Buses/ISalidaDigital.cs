namespace Hidroponia.Hardware.Buses;

/// <summary>Un pin de salida digital (alto = 3.3 V, bajo = 0 V).</summary>
public interface ISalidaDigital : IDisposable
{
    int Pin { get; }
    bool Valor { get; }
    void Escribir(bool alto);
}
