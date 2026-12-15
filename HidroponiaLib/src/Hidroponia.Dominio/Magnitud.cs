namespace Hidroponia.Dominio;

/// <summary>Variables físicas que mide el sistema. Es el "idioma común" entre los
/// drivers (que producen mediciones) y el dominio (que las evalúa).</summary>
public enum Magnitud
{
    TemperaturaAgua,
    TemperaturaAire,
    HumedadAire,
    Luminosidad
}

public static class MagnitudExtensiones
{
    public static string Unidad(this Magnitud m) => m switch
    {
        Magnitud.TemperaturaAgua or Magnitud.TemperaturaAire => "°C",
        Magnitud.HumedadAire => "%",
        Magnitud.Luminosidad => "lx",
        _ => ""
    };

    public static string Nombre(this Magnitud m) => m switch
    {
        Magnitud.TemperaturaAgua => "Temperatura del agua",
        Magnitud.TemperaturaAire => "Temperatura del aire",
        Magnitud.HumedadAire => "Humedad del aire",
        Magnitud.Luminosidad => "Luminosidad",
        _ => m.ToString()
    };
}
