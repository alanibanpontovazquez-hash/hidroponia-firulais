namespace Hidroponia.Dominio;

public enum EstadoMaduracion
{
    EnCrecimiento,
    ListoParaCosechar,
    CosechaAtrasada
}

/// <summary>Una siembra concreta de una <see cref="Planta"/>: cuándo se sembró, cuántas
/// plantas y dónde. Calcula la maduración y evalúa las mediciones contra los umbrales
/// de la etapa en la que va.</summary>
public sealed class Cultivo
{
    public string Id { get; }
    public Planta Planta { get; }
    public DateOnly FechaSiembra { get; }
    public int NumeroPlantas { get; }
    public string Ubicacion { get; }

    public Cultivo(string id, Planta planta, DateOnly fechaSiembra, int numeroPlantas, string ubicacion = "")
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("El cultivo necesita un identificador.");
        if (numeroPlantas <= 0) throw new ArgumentException("El número de plantas debe ser mayor que cero.");
        Id = id;
        Planta = planta ?? throw new ArgumentNullException(nameof(planta));
        FechaSiembra = fechaSiembra;
        NumeroPlantas = numeroPlantas;
        Ubicacion = ubicacion;
    }

    public int DiasDesdeSiembra(DateOnly hoy)
    {
        int dias = hoy.DayNumber - FechaSiembra.DayNumber;
        if (dias < 0) throw new ArgumentException($"La fecha {hoy} es anterior a la siembra ({FechaSiembra}).");
        return dias;
    }

    public EtapaCrecimiento EtapaActual(DateOnly hoy) => Planta.EtapaEnDia(DiasDesdeSiembra(hoy));

    /// <summary>Avance hacia la cosecha, de 0 a 100 %.</summary>
    public double PorcentajeMaduracion(DateOnly hoy)
        => Math.Round(Math.Min(100.0, 100.0 * DiasDesdeSiembra(hoy) / Planta.DiasCosechaMin), 1);

    public EstadoMaduracion Maduracion(DateOnly hoy)
    {
        int d = DiasDesdeSiembra(hoy);
        return d < Planta.DiasCosechaMin ? EstadoMaduracion.EnCrecimiento
             : d <= Planta.DiasCosechaMax ? EstadoMaduracion.ListoParaCosechar
             : EstadoMaduracion.CosechaAtrasada;
    }

    public DateOnly CosechaDesde => FechaSiembra.AddDays(Planta.DiasCosechaMin);
    public DateOnly CosechaHasta => FechaSiembra.AddDays(Planta.DiasCosechaMax);

    /// <summary>Compara cada medición con el umbral de la etapa actual. La luminosidad
    /// solo se evalúa durante el periodo de luz (de noche siempre saldría "crítica").</summary>
    public EvaluacionCultivo Evaluar(IEnumerable<Medicion> mediciones, DateOnly hoy, bool periodoDeLuz = true)
    {
        int dia = DiasDesdeSiembra(hoy);
        var etapa = Planta.EtapaEnDia(dia);
        var resultados = new List<ResultadoVariable>();
        foreach (var m in mediciones)
        {
            if (m.Magnitud == Magnitud.Luminosidad && !periodoDeLuz) continue;
            if (etapa.Umbrales.TryGetValue(m.Magnitud, out var umbral))
                resultados.Add(new ResultadoVariable(m, umbral, umbral.Clasificar(m.Valor)));
        }
        return new EvaluacionCultivo(this, etapa, dia, Maduracion(hoy), resultados);
    }

    public override string ToString() => $"{Id}: {NumeroPlantas} × {Planta.Nombre}, sembrado el {FechaSiembra:dd/MM/yyyy}";
}

public sealed record ResultadoVariable(Medicion Medicion, Umbral Umbral, EstadoVariable Estado)
{
    public string Mensaje => Umbral.Describir(Medicion.Valor);
}

public sealed record EvaluacionCultivo(
    Cultivo Cultivo, EtapaCrecimiento Etapa, int Dia, EstadoMaduracion Maduracion,
    IReadOnlyList<ResultadoVariable> Resultados)
{
    /// <summary>El peor estado entre todas las variables evaluadas.</summary>
    public EstadoVariable EstadoGeneral =>
        Resultados.Aggregate(EstadoVariable.Ideal, (acc, r) => acc.Peor(r.Estado));

    public EstadoVariable? EstadoDe(Magnitud magnitud) =>
        Resultados.FirstOrDefault(r => r.Medicion.Magnitud == magnitud)?.Estado;
}
