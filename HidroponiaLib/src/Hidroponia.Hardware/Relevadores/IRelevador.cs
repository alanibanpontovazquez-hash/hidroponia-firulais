namespace Hidroponia.Hardware.Relevadores;

/// <summary>Contrato común de los relevadores, sin importar si se controlan por un pin
/// GPIO o por un expansor I2C. El controlador del rack solo conoce esta interfaz.</summary>
public interface IRelevador
{
    string Nombre { get; }
    bool Encendido { get; }
    void Encender();
    void Apagar();
}

public static class RelevadorExtensiones
{
    public static void Establecer(this IRelevador relevador, bool encendido)
    {
        if (encendido) relevador.Encender();
        else relevador.Apagar();
    }
}
