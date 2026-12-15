namespace Hidroponia.Dominio;

/// <summary>Un valor medido por un sensor en un momento dado.</summary>
/// <param name="Magnitud">Qué se midió.</param>
/// <param name="Valor">Valor en la unidad de la magnitud (°C, %, lx).</param>
/// <param name="Fecha">Momento de la lectura.</param>
/// <param name="Origen">Sensor que la produjo, por ejemplo "DS18B20 28-0123456789ab".</param>
public readonly record struct Medicion(Magnitud Magnitud, double Valor, DateTime Fecha, string Origen)
{
    public string Unidad => Magnitud.Unidad();

    public override string ToString() => $"{Magnitud.Nombre()}: {Valor:0.##} {Unidad} ({Origen})";
}
