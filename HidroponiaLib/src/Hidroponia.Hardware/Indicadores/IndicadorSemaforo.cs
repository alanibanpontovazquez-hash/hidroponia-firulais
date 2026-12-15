using Hidroponia.Dominio;
using Hidroponia.Hardware.Buses;

namespace Hidroponia.Hardware.Indicadores;

/// <summary>Tres LEDs (verde, amarillo, rojo) que muestran un <see cref="EstadoVariable"/>.
/// Reutiliza <see cref="ISalidaDigital"/>, igual que los relevadores.</summary>
public sealed class IndicadorSemaforo : IDisposable
{
    private readonly ISalidaDigital _verde, _amarillo, _rojo;

    public EstadoVariable? Actual { get; private set; }

    public IndicadorSemaforo(ISalidaDigital verde, ISalidaDigital amarillo, ISalidaDigital rojo)
    {
        _verde = verde;
        _amarillo = amarillo;
        _rojo = rojo;
        Apagar();
    }

    public void Mostrar(EstadoVariable estado)
    {
        _verde.Escribir(estado == EstadoVariable.Ideal);
        _amarillo.Escribir(estado == EstadoVariable.Precaucion);
        _rojo.Escribir(estado == EstadoVariable.Critico);
        Actual = estado;
    }

    public void Apagar()
    {
        _verde.Escribir(false);
        _amarillo.Escribir(false);
        _rojo.Escribir(false);
        Actual = null;
    }

    /// <summary>Enciende cada LED un momento para comprobar las conexiones.</summary>
    public void Probar(int milisegundos = 400, Action<int>? esperar = null)
    {
        esperar ??= Thread.Sleep;
        foreach (var e in new[] { EstadoVariable.Ideal, EstadoVariable.Precaucion, EstadoVariable.Critico })
        {
            Mostrar(e);
            esperar(milisegundos);
        }
        Apagar();
    }

    public void Dispose()
    {
        try { Apagar(); } catch (ObjectDisposedException) { }
        _verde.Dispose();
        _amarillo.Dispose();
        _rojo.Dispose();
    }
}
