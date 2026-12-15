using Hidroponia.Hardware.Buses;

namespace Hidroponia.Hardware.Relevadores;

/// <summary>Relevador controlado por un pin GPIO. La mayoría de los módulos de relevador
/// son "activos en bajo": se encienden cuando la entrada IN recibe 0 V.</summary>
public sealed class RelevadorGpio : IRelevador, IDisposable
{
    private readonly ISalidaDigital _salida;
    private readonly bool _activoEnBajo;

    public string Nombre { get; }
    public bool Encendido { get; private set; }

    public RelevadorGpio(string nombre, ISalidaDigital salida, bool activoEnBajo = true)
    {
        Nombre = nombre;
        _salida = salida;
        _activoEnBajo = activoEnBajo;
        Apagar();   // estado seguro al crear
    }

    public void Encender()
    {
        _salida.Escribir(!_activoEnBajo);
        Encendido = true;
    }

    public void Apagar()
    {
        _salida.Escribir(_activoEnBajo);
        Encendido = false;
    }

    public void Dispose()
    {
        try { Apagar(); } catch (ObjectDisposedException) { }
        _salida.Dispose();
    }
}
