namespace Hidroponia.Dominio;

/// <summary>Resultado de comparar una medición contra su umbral. El orden numérico
/// importa: un valor mayor es peor, así se puede obtener el "peor estado".</summary>
public enum EstadoVariable
{
    /// <summary>Dentro del rango ideal (LED verde).</summary>
    Ideal = 0,
    /// <summary>Fuera del ideal pero tolerable: vigilar (LED amarillo).</summary>
    Precaucion = 1,
    /// <summary>Fuera del rango tolerable: puede dañar la planta (LED rojo).</summary>
    Critico = 2
}

public static class EstadoVariableExtensiones
{
    public static string Color(this EstadoVariable e) => e switch
    {
        EstadoVariable.Ideal => "verde",
        EstadoVariable.Precaucion => "amarillo",
        _ => "rojo"
    };

    public static EstadoVariable Peor(this EstadoVariable a, EstadoVariable b) => (EstadoVariable)Math.Max((int)a, (int)b);
}
