namespace Hidroponia.Dominio;

/// <summary>Intervalo cerrado [Min, Max].</summary>
public readonly record struct Rango
{
    public double Min { get; }
    public double Max { get; }

    public Rango(double min, double max)
    {
        if (double.IsNaN(min) || double.IsNaN(max)) throw new ArgumentException("Los límites no pueden ser NaN.");
        if (min > max) throw new ArgumentException($"El mínimo ({min}) no puede ser mayor que el máximo ({max}).");
        Min = min;
        Max = max;
    }

    public bool Contiene(double valor) => valor >= Min && valor <= Max;

    public bool ContieneRango(Rango otro) => otro.Min >= Min && otro.Max <= Max;

    public override string ToString() => $"{Min:0.##}–{Max:0.##}";
}
