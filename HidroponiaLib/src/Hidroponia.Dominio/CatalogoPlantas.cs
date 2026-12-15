namespace Hidroponia.Dominio;

/// <summary>Perfiles listos para usar. Agregar otra especie no requiere cambiar ninguna
/// clase: solo se describe con los mismos modelos.
/// Valores de referencia del proyecto para cultivo hidropónico en interior; ajustarlos
/// con la experiencia del propio rack.</summary>
public static class CatalogoPlantas
{
    public static Planta LechugaRomana { get; } = CrearLechugaRomana();
    public static Planta Albahaca { get; } = CrearAlbahaca();

    public static IReadOnlyList<Planta> Todas { get; } = new[] { LechugaRomana, Albahaca };

    private static Planta CrearLechugaRomana()
    {
        // El agua es igual en todas las etapas: 18–22 °C ideal; arriba de 25 °C baja el
        // oxígeno disuelto y aparece pudrición de raíz; abajo de 15 °C casi no crece.
        Umbral agua = Umbral.Crear(Magnitud.TemperaturaAgua, 18, 22, 15, 25);

        return new Planta("Lechuga romana", "Lactuca sativa var. longifolia", new[]
        {
            new EtapaCrecimiento("Germinación", 0, 5, horasLuz: 12, new[]
            {
                agua,
                Umbral.Crear(Magnitud.TemperaturaAire, 18, 22, 15, 26),
                Umbral.Crear(Magnitud.HumedadAire, 70, 90, 60, 95),
                Umbral.Crear(Magnitud.Luminosidad, 1000, 6000, 300, 10000)
            }),
            new EtapaCrecimiento("Plántula", 6, 14, horasLuz: 16, new[]
            {
                agua,
                Umbral.Crear(Magnitud.TemperaturaAire, 16, 24, 12, 28),
                Umbral.Crear(Magnitud.HumedadAire, 60, 75, 50, 85),
                Umbral.Crear(Magnitud.Luminosidad, 5000, 15000, 2000, 25000)
            }),
            new EtapaCrecimiento("Crecimiento vegetativo", 15, 29, horasLuz: 14, new[]
            {
                agua,
                Umbral.Crear(Magnitud.TemperaturaAire, 16, 24, 10, 28),
                Umbral.Crear(Magnitud.HumedadAire, 50, 70, 40, 80),
                Umbral.Crear(Magnitud.Luminosidad, 10000, 25000, 5000, 40000)
            }),
            new EtapaCrecimiento("Cosecha", 30, 40, horasLuz: 14, new[]
            {
                agua,
                Umbral.Crear(Magnitud.TemperaturaAire, 16, 22, 10, 26),
                Umbral.Crear(Magnitud.HumedadAire, 50, 70, 40, 80),
                Umbral.Crear(Magnitud.Luminosidad, 10000, 25000, 5000, 40000)
            })
        }, diasCosechaMin: 30, diasCosechaMax: 40);
    }

    private static Planta CrearAlbahaca()
    {
        Umbral agua = Umbral.Crear(Magnitud.TemperaturaAgua, 20, 25, 17, 28);
        return new Planta("Albahaca", "Ocimum basilicum", new[]
        {
            new EtapaCrecimiento("Germinación", 0, 7, horasLuz: 14, new[]
            {
                agua,
                Umbral.Crear(Magnitud.TemperaturaAire, 21, 27, 18, 30),
                Umbral.Crear(Magnitud.HumedadAire, 65, 85, 55, 95),
                Umbral.Crear(Magnitud.Luminosidad, 2000, 8000, 500, 12000)
            }),
            new EtapaCrecimiento("Crecimiento vegetativo", 8, 69, horasLuz: 16, new[]
            {
                agua,
                Umbral.Crear(Magnitud.TemperaturaAire, 20, 28, 15, 32),
                Umbral.Crear(Magnitud.HumedadAire, 40, 60, 30, 75),
                Umbral.Crear(Magnitud.Luminosidad, 15000, 35000, 8000, 50000)
            })
        }, diasCosechaMin: 50, diasCosechaMax: 70);
    }
}
