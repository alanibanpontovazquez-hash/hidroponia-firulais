// Centro de control CONCURRENTE del rack de hidroponía (Raspberry Pi 4 "firulais").
//
//   Hilo 1  sensores        lee DS18B20, DHT22, BH1750 y HW-038/ADS1115 cada 3 s
//   Hilo 2  reglas          compara con los umbrales y acciona relevadores y semáforos
//   Hilo 3  web             página de control por el hotspot (http://10.42.0.1:8080)
//   Hilo 4  sincronización  SQLite, datos.json (páginas :80 y :5001) y la nube (GitHub)
//   Hilo principal          vigilante: revisa que los 4 hilos sigan latiendo
//
//   dotnet run --project apps/Hidroponia.CentroControl                                  (Raspberry)
//   dotnet run --project apps/Hidroponia.CentroControl -- --simulado --web ./api --bd ./prueba.db
//
// Opciones: --puerto 8080 · --siembra 2026-09-19 · --horas-luz 16 · --inicio-luz 6
//           --bomba-dia 10 · --bomba-noche 5   (minutos de bomba por cada 30 min)

using System.Globalization;
using System.Runtime.InteropServices;
using Hidroponia.CentroControl;
using Hidroponia.Dominio;

var inv = CultureInfo.InvariantCulture;
string? Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

bool simulado = args.Contains("--simulado");
string carpetaWeb = Arg("--web") ?? "/var/www/html/api";
string rutaBd = Arg("--bd") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "hidroponia.db");
int puerto = int.TryParse(Arg("--puerto"), out var pu) ? pu : 8080;
DateOnly? siembraFija = DateOnly.TryParse(Arg("--siembra"), inv, out var fs) ? fs : null;

var config = new Configuracion(
    Cultivo: new Cultivo("rack-1", CatalogoPlantas.LechugaRomana, siembraFija ?? new DateOnly(2026, 9, 19), 12, "Rack NFT de 3 niveles"),
    PlantaWeb: null,
    Rangos: new Dictionary<string, RangoWeb>(),
    NivelSeco: 0.05, NivelLleno: 1.50, NivelCalibrado: false,
    HorasLuzFijas: double.TryParse(Arg("--horas-luz"), NumberStyles.Float, inv, out var hl) ? hl : null,
    InicioLuz: double.TryParse(Arg("--inicio-luz"), NumberStyles.Float, inv, out var il) ? il : 6,
    BombaDia: int.TryParse(Arg("--bomba-dia"), out var bd) ? Math.Clamp(bd, 0, 30) : 10,
    BombaNoche: int.TryParse(Arg("--bomba-noche"), out var bn) ? Math.Clamp(bn, 0, 30) : 5);

var estado = new EstadoCompartido(config, simulado);
var cred = new Credenciales();

// Apagado ordenado con Ctrl+C (terminal) o SIGTERM (systemctl stop)
using var apagar = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; apagar.Cancel(); };
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; apagar.Cancel(); });

Console.WriteLine("Centro de control concurrente · Sistema de Hidroponía Inteligente · Equipo 8");
Console.WriteLine(simulado ? "MODO SIMULADO (sin hardware)" : "Hardware real de la Raspberry Pi");
Console.WriteLine($"Control: http://10.42.0.1:{puerto}   ·   Páginas: http://10.42.0.1 y :5001   ·   BD: {rutaBd}\n");

using var hardware = new HardwareRack(simulado);
var hilos = new HiloBase[]
{
    new HiloSincronizacion(estado, cred, rutaBd, carpetaWeb, siembraFija),   // primero: carga la configuración
    new HiloReglas(estado, hardware.Salidas),
    new HiloSensores(estado, hardware.Entradas),
    new HiloWeb(estado, cred, puerto)
};
foreach (var h in hilos) h.Iniciar(apagar.Token);
estado.Anotar("inicio", $"Centro de control iniciado con {hilos.Length} hilos ({string.Join(", ", hilos.Select(h => h.Nombre))})");

// ------------------------------------------------------------ Vigilante (hilo principal)
var reportados = new HashSet<string>();
var ultimoResumen = DateTime.MinValue;
var reglas = hilos[1];
while (!apagar.IsCancellationRequested)
{
    apagar.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(2));
    foreach (var info in estado.Hilos.Values)
    {
        if (!info.Activo && reportados.Add(info.Nombre))
            estado.Anotar("vigilante", $"El hilo {info.Nombre} no late desde {info.UltimoLatido:HH:mm:ss}");
        else if (info.Activo && reportados.Remove(info.Nombre))
            estado.Anotar("vigilante", $"El hilo {info.Nombre} volvió a latir");
    }
    // Si el motor de reglas murió, nadie es dueño de los GPIO: el vigilante deja todo apagado
    if (!reglas.Vivo && !apagar.IsCancellationRequested)
    {
        hardware.Salidas.ApagarTodo();
        estado.Anotar("vigilante", "El motor de reglas se detuvo: bomba, lámparas y semáforos APAGADOS por seguridad");
        apagar.Cancel();
    }
    if ((DateTime.Now - ultimoResumen).TotalSeconds >= 10 && estado.Estado is { } e)
    {
        ultimoResumen = DateTime.Now;
        string L(string clave) => e.Datos["lecturas"] is Dictionary<string, object?> d && d[clave] is { } o
            ? o.GetType().GetProperty("valor")?.GetValue(o)?.ToString() ?? "--" : "--";
        var r = e.Registro;
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] agua {L("temperaturaAgua")} °C · nivel {L("nivelAgua")} % · aire {L("temperaturaAire")} °C · " +
                          $"hum {L("humedad")} % · luz {L("luz")} lx · bomba {(r.Bomba ? "ON" : "OFF")} ({e.ModoBomba}) · " +
                          $"lámparas {(r.Lamparas ? "ON" : "OFF")} ({e.ModoLamparas}) · hilos " +
                          string.Join(" ", estado.Hilos.Values.OrderBy(h => h.Nombre).Select(h => $"{h.Nombre[0]}:{(h.Activo ? "ok" : "!!")}")));
    }
}

Console.WriteLine("\nDeteniendo hilos…");
foreach (var h in Enumerable.Reverse(hilos))
    if (!h.Esperar(TimeSpan.FromSeconds(10))) Console.WriteLine($"  ! {h.Nombre} no terminó a tiempo");
hardware.Salidas.ApagarTodo();
Console.WriteLine("Centro de control detenido. Relevadores y LEDs apagados.");
