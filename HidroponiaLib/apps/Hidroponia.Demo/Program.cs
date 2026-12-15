// Demostración de la librería: lee todos los sensores, evalúa el cultivo de lechuga,
// muestra el estado del agua en el semáforo de LEDs y controla bomba y lámparas.
//
//   dotnet run                 -> usa el hardware real de la Raspberry
//   dotnet run -- --simulado   -> funciona en cualquier computadora, sin hardware

using Hidroponia.Dominio;
using Hidroponia.Hardware;
using Hidroponia.Hardware.Buses;
using Hidroponia.Hardware.Indicadores;
using Hidroponia.Hardware.Placa;
using Hidroponia.Hardware.Relevadores;
using Hidroponia.Hardware.Sensores;
using Hidroponia.Hardware.Simulacion;

bool simulado = args.Contains("--simulado");
bool salir = false;
Console.CancelKeyPress += (_, e) => { e.Cancel = true; salir = true; };

var cultivo = new Cultivo("rack-1", CatalogoPlantas.LechugaRomana, new DateOnly(2026, 9, 19), 12, "Rack NFT de 3 niveles");

var sensores = new List<ISensor>();
var liberar = new List<IDisposable>();
PlacaRaspberry? placa = null;
IndicadorSemaforo semaforo;
IRelevador bomba, lamparas;

if (simulado)
{
    var reloj = DateTime.Now;
    double Onda(double centro, double amplitud, double periodoSeg) =>
        centro + amplitud * Math.Sin((DateTime.Now - reloj).TotalSeconds * 2 * Math.PI / periodoSeg);

    var oneWire = new OneWireSimulado().Agregar("28-00000a1b2c3d", () => Onda(21.5, 5, 90));
    sensores.AddRange(Ds18b20.Detectar(oneWire));
    sensores.Add(new Dht22(IioSimulado.Dht22(() => Onda(21, 2, 300), () => Onda(60, 8, 240)), esperar: _ => { }));
    sensores.Add(new Bh1750(I2cSimulado.Bh1750(() => Onda(16000, 6000, 200)), esperar: _ => { }));

    semaforo = new IndicadorSemaforo(new SalidaSimulada(PinesHidroponia.LedVerde),
                                     new SalidaSimulada(PinesHidroponia.LedAmarillo),
                                     new SalidaSimulada(PinesHidroponia.LedRojo));
    bomba = new RelevadorGpio("Bomba", new SalidaSimulada(PinesHidroponia.RelevadorBomba));
    lamparas = new RelevadorGpio("Lámparas", new SalidaSimulada(PinesHidroponia.RelevadorLamparas));
    Console.WriteLine("MODO SIMULADO: no se usa ningún pin real.\n");
}
else
{
    placa = new PlacaRaspberry();

    var ds = Ds18b20.Detectar(placa.OneWire());
    if (ds.Count == 0) Console.WriteLine("Aviso: no se encontró ningún DS18B20 (¿1-Wire activado y resistencia de 4.7 kΩ?).");
    sensores.AddRange(ds);

    var iio = placa.Iio();
    if (iio.Disponible) sensores.Add(new Dht22(iio));
    else Console.WriteLine("Aviso: no se encontró el DHT22 (falta dtoverlay=dht11,gpiopin=23 en config.txt).");

    try
    {
        var bh = new Bh1750(placa.I2c(Bh1750.DireccionAddrBajo));
        sensores.Add(bh);
        liberar.Add(bh);
    }
    catch (SensorException ex) { Console.WriteLine($"Aviso: BH1750 no disponible ({ex.Message})."); }

    semaforo = placa.Semaforo();
    bomba = placa.Relevador("Bomba", PinesHidroponia.RelevadorBomba);
    lamparas = placa.Relevador("Lámparas", PinesHidroponia.RelevadorLamparas);
}

Console.WriteLine($"Cultivo: {cultivo}");
Console.WriteLine($"Sensores: {string.Join(", ", sensores.Select(s => $"{s.Modelo} ({s.Id})"))}");
Console.WriteLine("Ctrl+C para salir.\n");
semaforo.Probar();

while (!salir)
{
    var ahora = DateTime.Now;
    var hoy = DateOnly.FromDateTime(ahora);
    var etapa = cultivo.EtapaActual(hoy);

    // Actuadores: lámparas desde las 06:00 durante las horas de luz de la etapa; bomba 15 min sí / 15 no.
    double hora = ahora.TimeOfDay.TotalHours;
    bool periodoDeLuz = hora >= 6 && hora < 6 + etapa.HorasLuz;
    lamparas.Establecer(periodoDeLuz);
    bomba.Establecer(ahora.Minute / 15 % 2 == 0);

    var mediciones = new List<Medicion>();
    foreach (var s in sensores)
    {
        if (s.IntentarLeer(out var m, out var error)) mediciones.AddRange(m);
        else Console.WriteLine($"  ! {error}");
    }

    var evaluacion = cultivo.Evaluar(mediciones, hoy, periodoDeLuz);
    var estadoAgua = evaluacion.EstadoDe(Magnitud.TemperaturaAgua);
    if (estadoAgua is { } e) semaforo.Mostrar(e); else semaforo.Apagar();

    Console.WriteLine($"[{ahora:HH:mm:ss}] Día {evaluacion.Dia} · {etapa.Nombre} · " +
                      $"{cultivo.PorcentajeMaduracion(hoy)} % maduración ({evaluacion.Maduracion}) · LED {estadoAgua?.Color() ?? "apagado"} · " +
                      $"bomba {(bomba.Encendido ? "ON" : "OFF")} · lámparas {(lamparas.Encendido ? "ON" : "OFF")}");
    foreach (var r in evaluacion.Resultados)
        Console.WriteLine($"    {r.Medicion.Magnitud.Nombre(),-22} {r.Medicion.Valor,9:0.##} {r.Medicion.Unidad,-3} {r.Estado.Color(),-9} {r.Mensaje}");

    for (int i = 0; i < 50 && !salir; i++) Thread.Sleep(100);
}

semaforo.Apagar();
bomba.Apagar();
lamparas.Apagar();
foreach (var d in liberar) d.Dispose();
placa?.Dispose();
Console.WriteLine("\nTodo apagado. Fin.");
