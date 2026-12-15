// CONTROL DEL RACK HIDROPÓNICO con la lógica de la puerta automática
// Aguilar Mérida Eric Alexander · Equipo 8 · Tópicos Avanzados de Programación · TESE
//
// La puerta automática tenía: un sensor que se lee todo el tiempo, una máquina de estados que
// decide qué hace el motor, una regla de SEGURIDAD que interrumpe el movimiento, paro de
// emergencia y control manual desde una página web. Aquí esa misma lógica controla el rack:
//
//   Puerta automática                     →  Rack hidropónico
//   HC-SR04 (distancia)                   →  DS18B20, DHT22, BH1750 y nivel HW-038/ADS1115
//   Motor de la puerta                    →  relevador de la BOMBA (GPIO5) y de LÁMPARAS (GPIO6)
//   Abrir / cerrar automático             →  ciclo de riego, fotoperiodo y ventilación
//   Reabrir si hay alguien al cerrar      →  bloquear la bomba si baja el nivel, aun regando
//   Paro de emergencia                    →  paro: apaga todos los relevadores
//   Botones de la página                  →  regar ahora, luz manual, paro/reanudar
//
// Hilos (igual que la puerta):
//   sensores (cada 2 s)  → único que lee los buses 1-Wire, IIO e I2C
//   control  (cada 200 ms) → máquinas de estado y relevadores (único que escribe en los GPIO)
//   web      (continuo)  → http://<ip>:8091, /api/estado y /api/orden
//
//   dotnet run                → hardware real de la Raspberry (firulais)
//   dotnet run -- --simulado  → sin hardware; la página trae botones para provocar escenarios
//   --demo                    → tiempos cortos (riego 15 s / pausa 30 s) para la demostración

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Hidroponia.CentroControl;
using Hidroponia.ControlRack;
using Hidroponia.Dominio;
using Hidroponia.Hardware.Indicadores;
using Hidroponia.Hardware.Relevadores;
using Hidroponia.Hardware.Sensores;
using Hidroponia.Hardware.Simulacion;

bool simulado = args.Contains("--simulado");
// --demo o el archivo demo.flag junto al programa (el portal lo crea o lo borra) → tiempos cortos
bool demo = args.Contains("--demo") || File.Exists(Path.Combine(AppContext.BaseDirectory, "demo.flag"));
int puerto = args.SkipWhile(a => a != "--puerto").Skip(1).Select(int.Parse).FirstOrDefault(8091);
var cfg = demo ? Config.Demo : Config.Normal;

var rack = new Rack(simulado);
var ordenes = new ConcurrentQueue<string>();
var sim = new Simulador();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
// systemctl stop manda SIGTERM: se atiende igual que Ctrl+C para apagar los relevadores antes de salir
using var alTerminar = System.Runtime.InteropServices.PosixSignalRegistration.Create(
    System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; cts.Cancel(); });

EntradasRack entradas; SalidasRack salidas; HardwareRack? hw = null;
if (simulado)
{
    entradas = new EntradasRack
    {
        OneWire = new OneWireSimulado().Agregar("28-00000a1b2c3d", () => sim.TempAgua),
        Iio = IioSimulado.Dht22(() => sim.TempAire, () => sim.Humedad),
        CrearBh1750 = () => new Bh1750(I2cSimulado.Bh1750(() => sim.Lux), esperar: _ => { }),
        CrearNivel = () => new SensorNivelAgua(() => sim.VoltsNivel)
    };
    SalidaSimulada S() => new();
    salidas = new SalidasRack
    {
        LedAgua = new IndicadorSemaforo(S(), S(), S()), LedLuz = new IndicadorSemaforo(S(), S(), S()),
        LedAire = new IndicadorSemaforo(S(), S(), S()),
        Bomba = new RelevadorGpio("Bomba", S()), Lamparas = new RelevadorGpio("Lámparas", S())
    };
}
else { hw = new HardwareRack(simulado: false); entradas = hw.Entradas; salidas = hw.Salidas; }

Console.WriteLine("=== Control del rack hidropónico · lógica de la puerta automática · Equipo 8 ===");
Console.WriteLine($"Modo: {(simulado ? "SIMULADO" : "HARDWARE REAL")}{(demo ? " · tiempos de demostración" : "")}");
Console.WriteLine($"Página: http://localhost:{puerto}  (celular en el hotspot: http://10.42.0.1:{puerto})");
Console.WriteLine("Teclas: R regar · L luz manual/auto · P paro/reanudar · Q salir\n");

var hilos = new[]
{
    new Thread(() => HiloSensores(rack, entradas, cts.Token)) { Name = "sensores", IsBackground = true },
    new Thread(() => HiloControl(rack, salidas, ordenes, sim, cfg, cts.Token)) { Name = "control", IsBackground = true },
    new Thread(() => HiloWeb(rack, ordenes, puerto, cts.Token)) { Name = "web", IsBackground = true },
};
foreach (var h in hilos) h.Start();

// Hilo principal: teclado y bitácora en consola (solo cambios)
string ultima = "";
while (!cts.IsCancellationRequested)
{
    if (!Console.IsInputRedirected && Console.KeyAvailable)
        switch (char.ToUpperInvariant(Console.ReadKey(true).KeyChar))
        {
            case 'R': ordenes.Enqueue("regar"); break;
            case 'L': ordenes.Enqueue("luz"); break;
            case 'P': ordenes.Enqueue("paro"); break;
            case 'Q': cts.Cancel(); break;
        }
    var f = rack.Foto();
    var clave = $"{f.Bomba} {f.Luz} {f.Ventilacion} {f.Paro}";
    if (clave != ultima)
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] BOMBA {f.Bomba,-9} LUZ {f.Luz,-10} VENT {f.Ventilacion,-9} " +
                          $"agua {f.TempAgua,4:0.0}°C aire {f.TempAire,4:0.0}°C hum {f.Humedad,3:0}% luz {f.Lux,6:0} lx nivel {f.Nivel,3:0}%");
    ultima = clave;
    Thread.Sleep(200);
}
foreach (var h in hilos) h.Join(1500);
salidas.ApagarTodo();
hw?.Dispose();
Console.WriteLine("\nControl detenido. Relevadores apagados (estado seguro).");

// ============================================================ HILO 1 · SENSORES
static void HiloSensores(Rack r, EntradasRack hw, CancellationToken tk)
{
    var sondas = new List<Ds18b20>(); Dht22? dht = null; Bh1750? bh = null; SensorNivelAgua? nivel = null;
    var ultimaConexion = DateTime.MinValue;
    while (!tk.IsCancellationRequested)
    {
        if ((DateTime.Now - ultimaConexion).TotalSeconds >= 30)      // conecta lo que falte cada 30 s
        {
            if (sondas.Count == 0) sondas.AddRange(Ds18b20.Detectar(hw.OneWire));
            if (dht is null && hw.Iio is { Disponible: true }) dht = new Dht22(hw.Iio);
            if (bh is null) try { var b = hw.CrearBh1750(); b.LeerLux(); bh = b; } catch (Exception) { }
            if (nivel is null) try { var n = hw.CrearNivel(); n.LeerVoltaje(); nivel = n; } catch (Exception) { }
            ultimaConexion = DateTime.Now;
        }
        static double? Buscar(IReadOnlyList<Medicion>? ms, Magnitud m)
        {
            if (ms is not null) foreach (var x in ms) if (x.Magnitud == m) return x.Valor;
            return null;
        }
        double? Valor(ISensor? s, Magnitud m) => s is not null && s.IntentarLeer(out var ms, out _) ? Buscar(ms, m) : null;
        double? volts = null;
        if (nivel is not null) try { volts = nivel.LeerVoltaje(); } catch (Exception) { nivel = null; }

        IReadOnlyList<Medicion>? aire = null;
        if (dht is not null && !dht.IntentarLeer(out aire, out _)) aire = null;
        r.ActualizarSensores(
            Valor(sondas.FirstOrDefault(), Magnitud.TemperaturaAgua),
            Buscar(aire, Magnitud.TemperaturaAire),
            Buscar(aire, Magnitud.HumedadAire),
            Valor(bh, Magnitud.Luminosidad),
            volts is { } v ? SensorNivelAgua.Porcentaje(v, 0.05, 1.50) : null);
        tk.WaitHandle.WaitOne(TimeSpan.FromSeconds(2));
    }
}

// ============================================================ HILO 2 · CONTROL
// Tres máquinas de estado. Es el ÚNICO hilo que enciende o apaga relevadores.
static void HiloControl(Rack r, SalidasRack s, ConcurrentQueue<string> ordenes, Simulador sim, Config cfg, CancellationToken tk)
{
    var proteccion = new ProteccionBomba();
    DateTime desde = DateTime.Now;                        // inicio del estado actual de la bomba
    try
    {
        while (!tk.IsCancellationRequested)
        {
            while (ordenes.TryDequeue(out var o))
            {
                if (o.StartsWith("sim-")) sim.Escenario(o[4..], r); else r.Orden(o);
            }
            var f = r.Foto();

            // ---- Paro de emergencia: igual que en la puerta, todo se queda quieto (aquí: apagado)
            if (f.Paro)
            {
                s.ApagarTodo();
                r.Estados("DETENIDA", "APAGADA", "APAGADA");
                tk.WaitHandle.WaitOne(200); continue;
            }

            // ---- BOMBA: REPOSO → REGANDO → PAUSA → REGANDO …  con BLOQUEADA por seguridad
            proteccion.Actualizar(f.Nivel, cfg.NivelMinimo, cfg.NivelIdealMin);
            string bomba = f.Bomba == "DETENIDA" ? "REPOSO" : f.Bomba;
            var t = DateTime.Now - desde;
            string nueva = bomba switch
            {
                _ when proteccion.Bloqueada => "BLOQUEADA",          // ← la "reapertura de seguridad"
                "BLOQUEADA" => "REPOSO",                               // el nivel ya se recuperó
                "REPOSO" => "REGANDO",
                "REGANDO" when t >= cfg.Riego => "PAUSA",
                "PAUSA" when t >= cfg.Pausa || r.TomarRiegoManual() => "REGANDO",
                _ => bomba
            };
            if (nueva != bomba)
            {
                if (nueva == "BLOQUEADA") r.Evento($"Seguridad: nivel {f.Nivel:0} % bajo el mínimo, bomba bloqueada");
                if (bomba == "BLOQUEADA") r.Evento($"Nivel recuperado ({f.Nivel:0} %), bomba desbloqueada");
                desde = DateTime.Now;
            }
            if (nueva == "REGANDO" && bomba == "REGANDO") r.TomarRiegoManual(); // un riego manual mientras ya riega no se acumula
            s.Bomba.Establecer(nueva == "REGANDO");

            // ---- LÁMPARAS: fotoperiodo (6:00 a 22:00) y luz natural con histéresis, o manual
            string luz = f.LuzManual is { } m ? (m ? "MANUAL-ON" : "MANUAL-OFF")
                : !cfg.EnFotoperiodo(DateTime.Now) ? "NOCHE"
                : f.Lux is null ? f.Luz
                : f.Lux < cfg.LuxEncender ? "ENCENDIDA"
                : f.Lux > cfg.LuxApagar ? "APAGADA"
                : (f.Luz is "ENCENDIDA" ? "ENCENDIDA" : "APAGADA");
            s.Lamparas.Establecer(luz is "ENCENDIDA" or "MANUAL-ON");

            // ---- VENTILACIÓN: encender arriba de 26 °C o 85 % HR, apagar abajo de 24 °C y 80 % HR
            string vent = f.TempAire is null ? f.Ventilacion
                : (f.TempAire > cfg.TempEncender || f.Humedad > 85) ? "ENCENDIDA"
                : (f.TempAire < cfg.TempApagar && (f.Humedad ?? 0) < 80) ? "APAGADA" : f.Ventilacion;

            // ---- Semáforos de la protoboard
            s.LedAgua.Mostrar(nueva == "BLOQUEADA" ? EstadoVariable.Critico
                : f.Nivel < cfg.NivelIdealMin || f.TempAgua is < 18 or > 24 ? EstadoVariable.Precaucion : EstadoVariable.Ideal);
            s.LedLuz.Mostrar(luz is "ENCENDIDA" or "MANUAL-ON" ? EstadoVariable.Precaucion : EstadoVariable.Ideal);
            s.LedAire.Mostrar(vent == "ENCENDIDA" ? EstadoVariable.Critico
                : f.TempAire > cfg.TempApagar ? EstadoVariable.Precaucion : EstadoVariable.Ideal);

            r.Estados(nueva, luz, vent);
            sim.Avanzar(nueva == "REGANDO");                   // solo en simulación: el tanque baja al regar
            tk.WaitHandle.WaitOne(200);
        }
    }
    finally { s.ApagarTodo(); }                                // pase lo que pase, estado seguro
}

// ============================================================ HILO 3 · WEB
static void HiloWeb(Rack r, ConcurrentQueue<string> ordenes, int puerto, CancellationToken tk)
{
    var srv = new HttpListener();
    srv.Prefixes.Add($"http://*:{puerto}/");
    srv.Start();
    tk.Register(() => { try { srv.Stop(); } catch { } });
    var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));
    var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    var validas = new[] { "regar", "luz", "paro", "sim-calor", "sim-nivel", "sim-noche", "sim-normal" };
    // Mismo PIN que el centro de control (hash en /etc/hidroponia/centro.env, cargado por systemd)
    var cred = new Credenciales(); var sesiones = new Sesiones();
    static string? Token(HttpListenerRequest q) =>
        q.Headers["Authorization"] is { } h && h.StartsWith("Bearer ", StringComparison.Ordinal) ? h[7..].Trim() : null;
    while (!tk.IsCancellationRequested)
    {
        HttpListenerContext ctx;
        try { ctx = srv.GetContext(); } catch { break; }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var q = ctx.Request; byte[] b; var tipo = "application/json; charset=utf-8";
                if (q.Url!.AbsolutePath == "/") { b = Encoding.UTF8.GetBytes(html); tipo = "text/html; charset=utf-8"; }
                else if (q.Url.AbsolutePath == "/api/estado") b = JsonSerializer.SerializeToUtf8Bytes(r.Foto(), json);
                else if (q.Url.AbsolutePath == "/api/login" && q.HttpMethod == "POST")
                {
                    var ip = q.RemoteEndPoint?.Address.ToString() ?? "?";
                    var pin = new StreamReader(q.InputStream).ReadToEnd().Trim();
                    int espera = sesiones.SegundosBloqueada(ip);
                    if (!cred.HayPin) { ctx.Response.StatusCode = 403; b = Encoding.UTF8.GetBytes("{\"error\":\"Falta configurar el PIN\"}"); }
                    else if (espera > 0) { ctx.Response.StatusCode = 429; b = Encoding.UTF8.GetBytes($"{{\"error\":\"Demasiados intentos. Espera {espera} s\"}}"); }
                    else if (!cred.PinCorrecto(pin)) { sesiones.Fallo(ip); Thread.Sleep(400); ctx.Response.StatusCode = 401; b = Encoding.UTF8.GetBytes("{\"error\":\"PIN incorrecto\"}"); }
                    else b = JsonSerializer.SerializeToUtf8Bytes(new { token = sesiones.Crear(ip) });
                }
                else if (q.Url.AbsolutePath == "/api/orden" && q.HttpMethod == "POST")
                {
                    var ip = q.RemoteEndPoint?.Address.ToString() ?? "?";
                    var o = new StreamReader(q.InputStream).ReadToEnd().Trim().ToLowerInvariant();
                    // Con PIN configurado, toda orden pide sesión. Sin PIN, solo se permite en modo simulado.
                    bool autorizado = cred.HayPin ? sesiones.Valida(Token(q), ip) : r.Simulado;
                    bool ok = autorizado && validas.Contains(o) && (!o.StartsWith("sim-") || r.Simulado);
                    if (ok) ordenes.Enqueue(o);
                    if (!autorizado) ctx.Response.StatusCode = 401;
                    b = Encoding.UTF8.GetBytes(ok ? "{\"ok\":true}" : autorizado ? "{\"ok\":false}" : "{\"error\":\"Escribe el PIN del operador\"}");
                }
                else { ctx.Response.StatusCode = 404; b = Encoding.UTF8.GetBytes("{}"); }
                ctx.Response.ContentType = tipo;
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.OutputStream.Write(b);
                ctx.Response.Close();
            }
            catch { /* el navegador cerró la conexión */ }
        });
    }
}
