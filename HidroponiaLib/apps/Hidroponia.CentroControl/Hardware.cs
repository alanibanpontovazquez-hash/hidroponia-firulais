using Hidroponia.Hardware;
using Hidroponia.Hardware.Buses;
using Hidroponia.Hardware.Indicadores;
using Hidroponia.Hardware.Placa;
using Hidroponia.Hardware.Relevadores;
using Hidroponia.Hardware.Sensores;
using Hidroponia.Hardware.Simulacion;

namespace Hidroponia.CentroControl;

/// <summary>Entradas del rack. SOLO las usa el hilo de sensores.</summary>
public sealed class EntradasRack
{
    public required IBusOneWire OneWire { get; init; }
    public required IFuenteIio? Iio { get; init; }
    public required Func<Bh1750> CrearBh1750 { get; init; }
    public required Func<SensorNivelAgua> CrearNivel { get; init; }
}

/// <summary>Salidas del rack. SOLO las usa el hilo de reglas.</summary>
public sealed class SalidasRack
{
    public required IndicadorSemaforo LedAgua { get; init; }
    public required IndicadorSemaforo LedLuz { get; init; }
    public required IndicadorSemaforo LedAire { get; init; }
    public required IRelevador Bomba { get; init; }
    public required IRelevador Lamparas { get; init; }

    /// <summary>Estado seguro: todo apagado (se llama al detener o si el motor de reglas falla).</summary>
    public void ApagarTodo()
    {
        Bomba.Apagar();
        Lamparas.Apagar();
        LedAgua.Apagar();
        LedLuz.Apagar();
        LedAire.Apagar();
    }
}

/// <summary>Crea el hardware real (Raspberry Pi) o el simulado (computadora de desarrollo).</summary>
public sealed class HardwareRack : IDisposable
{
    private readonly PlacaRaspberry? _placa;
    public EntradasRack Entradas { get; }
    public SalidasRack Salidas { get; }

    public HardwareRack(bool simulado)
    {
        if (simulado)
        {
            var t0 = DateTime.Now;
            double Onda(double c, double a, double p) => c + a * Math.Sin((DateTime.Now - t0).TotalSeconds * 2 * Math.PI / p);
            Entradas = new EntradasRack
            {
                OneWire = new OneWireSimulado().Agregar("28-00000a1b2c3d", () => Onda(20.5, 3, 120)),
                Iio = IioSimulado.Dht22(() => Onda(21, 3, 300), () => Onda(60, 12, 240)),
                CrearBh1750 = () => new Bh1750(I2cSimulado.Bh1750(() => Math.Max(0, Onda(15000, 9000, 200))), esperar: _ => { }),
                CrearNivel = () => new SensorNivelAgua(() => Math.Max(0, Onda(1.0, 0.6, 180)))
            };
            Salidas = new SalidasRack
            {
                LedAgua = new IndicadorSemaforo(new SalidaSimulada(), new SalidaSimulada(), new SalidaSimulada()),
                LedLuz = new IndicadorSemaforo(new SalidaSimulada(), new SalidaSimulada(), new SalidaSimulada()),
                LedAire = new IndicadorSemaforo(new SalidaSimulada(), new SalidaSimulada(), new SalidaSimulada()),
                Bomba = new RelevadorGpio("Bomba", new SalidaSimulada()),
                Lamparas = new RelevadorGpio("Lámparas", new SalidaSimulada())
            };
            return;
        }

        var p = _placa = new PlacaRaspberry();
        // BH1750 (0x23) y ADS1115 (0x48) comparten SDA pin 3 / SCL pin 5: cada dispositivo
        // se abre una sola vez y se reutiliza en cada reintento.
        IDispositivoI2c? devBh = null, devAds = null;
        var alimNivel = p.Salida(PinesHidroponia.NivelVcc);   // GPIO24 (pin 18): alimenta el HW-038 solo al medir
        Entradas = new EntradasRack
        {
            OneWire = p.OneWire(),
            Iio = p.Iio(),
            CrearBh1750 = () => new Bh1750(new DispositivoCompartido(devBh ??= p.I2c(Bh1750.DireccionAddrBajo))),
            CrearNivel = () => new SensorNivelAgua(devAds ??= p.I2c(SensorNivelAgua.Direccion), alimNivel)
        };
        Salidas = new SalidasRack
        {
            LedAgua = p.Semaforo(PinesHidroponia.LedVerde, PinesHidroponia.LedAmarillo, PinesHidroponia.LedRojo),
            LedLuz = p.Semaforo(PinesHidroponia.LuzVerde, PinesHidroponia.LuzAmarillo, PinesHidroponia.LuzRojo),
            LedAire = p.Semaforo(PinesHidroponia.AireVerde, PinesHidroponia.AireAmarillo, PinesHidroponia.AireRojo),
            Bomba = p.Relevador("Bomba", PinesHidroponia.RelevadorBomba),
            Lamparas = p.Relevador("Lámparas", PinesHidroponia.RelevadorLamparas)
        };
    }

    public void Dispose() => _placa?.Dispose();
}

/// <summary>Envuelve el dispositivo I2C del BH1750 para que, al reiniciar el sensor,
/// no se cierre el bus (el mismo dispositivo se reutiliza en cada reintento).</summary>
public sealed class DispositivoCompartido : IDispositivoI2c
{
    private readonly IDispositivoI2c _real;
    public DispositivoCompartido(IDispositivoI2c real) => _real = real;
    public int Bus => _real.Bus;
    public int Direccion => _real.Direccion;
    public void Escribir(ReadOnlySpan<byte> datos) => _real.Escribir(datos);
    public void Leer(Span<byte> destino) => _real.Leer(destino);
    public void Dispose() { /* lo libera la PlacaRaspberry al final */ }
}
