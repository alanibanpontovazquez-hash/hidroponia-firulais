namespace Hidroponia.Dominio;

/// <summary>Perfil de una especie: qué necesita en cada etapa y cuándo se cosecha.
/// Es un "molde" reutilizable; cada siembra concreta es un <see cref="Cultivo"/>.</summary>
public sealed class Planta
{
    public string Nombre { get; }
    public string NombreCientifico { get; }
    public IReadOnlyList<EtapaCrecimiento> Etapas { get; }
    public int DiasCosechaMin { get; }
    public int DiasCosechaMax { get; }

    public Planta(string nombre, string nombreCientifico, IEnumerable<EtapaCrecimiento> etapas, int diasCosechaMin, int diasCosechaMax)
    {
        var lista = etapas.OrderBy(e => e.DiaInicio).ToList();
        if (lista.Count == 0) throw new ArgumentException("La planta necesita al menos una etapa.");
        if (lista[0].DiaInicio != 0) throw new ArgumentException("La primera etapa debe empezar en el día 0.");
        for (int i = 1; i < lista.Count; i++)
            if (lista[i].DiaInicio != lista[i - 1].DiaFin + 1)
                throw new ArgumentException($"Las etapas deben ser continuas: '{lista[i - 1].Nombre}' termina el día {lista[i - 1].DiaFin} y '{lista[i].Nombre}' empieza el {lista[i].DiaInicio}.");
        if (diasCosechaMin <= 0 || diasCosechaMax < diasCosechaMin) throw new ArgumentException("Ventana de cosecha inválida.");

        Nombre = nombre;
        NombreCientifico = nombreCientifico;
        Etapas = lista;
        DiasCosechaMin = diasCosechaMin;
        DiasCosechaMax = diasCosechaMax;
    }

    /// <summary>Etapa correspondiente a un día. Después de la última etapa se queda en la última.</summary>
    public EtapaCrecimiento EtapaEnDia(int dia)
    {
        if (dia < 0) throw new ArgumentOutOfRangeException(nameof(dia), "El día no puede ser negativo.");
        return Etapas.FirstOrDefault(e => e.Incluye(dia)) ?? Etapas[^1];
    }

    public Umbral? UmbralPara(Magnitud magnitud, int dia)
        => EtapaEnDia(dia).Umbrales.TryGetValue(magnitud, out var u) ? u : null;

    public override string ToString() => $"{Nombre} ({NombreCientifico})";
}
