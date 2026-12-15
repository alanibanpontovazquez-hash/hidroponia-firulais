namespace Hidroponia.Dominio;

/// <summary>Rangos de una magnitud para una etapa de la planta: el ideal (verde) y el
/// tolerable (amarillo). Todo lo que quede fuera del tolerable es crítico (rojo).</summary>
public sealed record Umbral
{
    public Magnitud Magnitud { get; }
    public Rango Ideal { get; }
    public Rango Tolerable { get; }

    public Umbral(Magnitud magnitud, Rango ideal, Rango tolerable)
    {
        if (!tolerable.ContieneRango(ideal))
            throw new ArgumentException($"{magnitud.Nombre()}: el rango ideal {ideal} debe estar dentro del tolerable {tolerable}.");
        Magnitud = magnitud;
        Ideal = ideal;
        Tolerable = tolerable;
    }

    public static Umbral Crear(Magnitud m, double idealMin, double idealMax, double tolerableMin, double tolerableMax)
        => new(m, new Rango(idealMin, idealMax), new Rango(tolerableMin, tolerableMax));

    public EstadoVariable Clasificar(double valor) =>
        Ideal.Contiene(valor) ? EstadoVariable.Ideal
        : Tolerable.Contiene(valor) ? EstadoVariable.Precaucion
        : EstadoVariable.Critico;

    public string Describir(double valor)
    {
        string u = Magnitud.Unidad();
        return Clasificar(valor) switch
        {
            EstadoVariable.Ideal => $"Dentro del rango ideal ({Ideal} {u})",
            EstadoVariable.Precaucion => valor < Ideal.Min
                ? $"Por debajo del ideal ({Ideal} {u}): vigilar"
                : $"Por encima del ideal ({Ideal} {u}): vigilar",
            _ => valor < Tolerable.Min
                ? $"Demasiado bajo (mínimo tolerable {Tolerable.Min:0.##} {u}): puede dañar la planta"
                : $"Demasiado alto (máximo tolerable {Tolerable.Max:0.##} {u}): puede dañar la planta"
        };
    }
}
