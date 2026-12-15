namespace Hidroponia.Dominio;

/// <summary>Fase fenológica de una planta (germinación, plántula, …) con sus propios
/// umbrales y horas de luz. Los días se cuentan desde la siembra (día 0).</summary>
public sealed class EtapaCrecimiento
{
    public string Nombre { get; }
    public int DiaInicio { get; }
    public int DiaFin { get; }
    public double HorasLuz { get; }
    public IReadOnlyDictionary<Magnitud, Umbral> Umbrales { get; }

    public EtapaCrecimiento(string nombre, int diaInicio, int diaFin, double horasLuz, IEnumerable<Umbral> umbrales)
    {
        if (string.IsNullOrWhiteSpace(nombre)) throw new ArgumentException("La etapa necesita un nombre.");
        if (diaInicio < 0 || diaFin < diaInicio) throw new ArgumentException($"Días inválidos en la etapa {nombre}: {diaInicio}–{diaFin}.");
        if (horasLuz < 0 || horasLuz > 24) throw new ArgumentException("Las horas de luz deben estar entre 0 y 24.");
        var dic = new Dictionary<Magnitud, Umbral>();
        foreach (var u in umbrales)
            if (!dic.TryAdd(u.Magnitud, u)) throw new ArgumentException($"La etapa {nombre} repite el umbral de {u.Magnitud.Nombre()}.");
        Nombre = nombre;
        DiaInicio = diaInicio;
        DiaFin = diaFin;
        HorasLuz = horasLuz;
        Umbrales = dic;
    }

    public bool Incluye(int dia) => dia >= DiaInicio && dia <= DiaFin;

    public override string ToString() => $"{Nombre} (días {DiaInicio}–{DiaFin})";
}
