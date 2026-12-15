// Simulación de una PUERTA AUTOMÁTICA en la Raspberry Pi 4 (C# / .NET)
// Equipo 8 · Tópicos Avanzados de Programación · TESE
//
// La puerta se abre sola cuando el sensor detecta a una persona, espera abierta y se cierra sola.
// También se controla desde la página web (abrir, cerrar, detener, velocidad) y desde el teclado.
// Seguridad: si detecta a alguien mientras se cierra, se vuelve a abrir; el botón de paro la detiene.
//
// Tres hilos:
//   Hilo sensor   (cada 100 ms) → distancia de la persona (simulada como un HC-SR04)
//   Hilo control  (cada 50 ms)  → máquina de estados y motor (posición 0 % = cerrada, 100 % = abierta)
//   Hilo web      (continuo)    → página http://<ip>:8090 y API para dar órdenes
//
//   dotnet run                 → simulación automática (llegan personas cada cierto tiempo)
//   dotnet run -- --manual     → las personas solo llegan cuando se oprime el botón en la página o la tecla P

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

bool manual = args.Contains("--manual");
int puerto = args.SkipWhile(a => a != "--puerto").Skip(1).Select(int.Parse).FirstOrDefault(8090);

var puerta = new Puerta();
var ordenes = new ConcurrentQueue<string>();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

Console.WriteLine("=== Simulación de puerta automática · Equipo 8 ===");
Console.WriteLine($"Página de control: http://localhost:{puerto}  (desde el celular: http://10.42.0.1:{puerto})");
Console.WriteLine("Teclas: A abrir · C cerrar · D detener/reanudar · P persona · + / - velocidad · Q salir\n");

var hilos = new[]
{
    new Thread(() => HiloSensor(puerta, manual, cts.Token)) { Name = "sensor", IsBackground = true },
    new Thread(() => HiloControl(puerta, ordenes, cts.Token)) { Name = "control", IsBackground = true },
    new Thread(() => HiloWeb(puerta, ordenes, puerto, cts.Token)) { Name = "web", IsBackground = true },
};
foreach (var h in hilos) h.Start();

// Hilo principal: teclado y línea de estado
var ultima = "";
while (!cts.IsCancellationRequested)
{
    if (!Console.IsInputRedirected && Console.KeyAvailable)
    {
        var k = char.ToUpperInvariant(Console.ReadKey(true).KeyChar);
        switch (k)
        {
            case 'A': ordenes.Enqueue("abrir"); break;
            case 'C': ordenes.Enqueue("cerrar"); break;
            case 'D': ordenes.Enqueue("detener"); break;
            case 'P': ordenes.Enqueue("persona"); break;
            case '+': ordenes.Enqueue("mas"); break;
            case '-': ordenes.Enqueue("menos"); break;
            case 'Q': cts.Cancel(); break;
        }
    }
    var f = puerta.Foto();
    var linea = $"[{DateTime.Now:HH:mm:ss}] {f.Estado,-9} posición {f.Posicion,5:0.0} % · distancia {f.Distancia,5:0} cm · " +
                $"velocidad {f.Velocidad} · {(f.Presencia ? "PERSONA" : "libre  ")}";
    if (f.Estado != ultima.Split(' ').ElementAtOrDefault(1)) Console.WriteLine(linea);
    ultima = linea;
    Thread.Sleep(200);
}
foreach (var h in hilos) h.Join(1000);
Console.WriteLine("\nSimulación detenida. Motor apagado.");

// ====================================================================== HILO 1 · SENSOR
// Simula un sensor ultrasónico HC-SR04 frente a la puerta: entrega la distancia en cm.
// Una persona se acerca desde 250 cm, se detiene en la puerta y después se aleja o la cruza.
static void HiloSensor(Puerta p, bool manual, CancellationToken tk)
{
    var azar = new Random(8);
    double distancia = 300, objetivo = 300;
    DateTime proxima = DateTime.Now.AddSeconds(3), salida = DateTime.MaxValue;
    while (!tk.IsCancellationRequested)
    {
        if (p.TomarPersonaNueva() || (!manual && DateTime.Now >= proxima && objetivo > 200))
        {
            objetivo = 20;                                        // alguien camina hacia la puerta
            salida = DateTime.Now.AddSeconds(3 + azar.Next(3));   // se queda unos segundos y cruza
            proxima = DateTime.Now.AddSeconds(16 + azar.Next(8));
        }
        if (DateTime.Now >= salida) { objetivo = 300; salida = DateTime.MaxValue; }
        distancia += Math.Clamp(objetivo - distancia, -12, 12);   // camina unos 1.2 m/s
        p.ActualizarSensor(distancia + azar.NextDouble() * 2 - 1);  // pequeño ruido como un sensor real
        tk.WaitHandle.WaitOne(100);
    }
}

// ====================================================================== HILO 2 · CONTROL
// Máquina de estados de la puerta y "motor" (servo/motorreductor simulado).
static void HiloControl(Puerta p, ConcurrentQueue<string> ordenes, CancellationToken tk)
{
    const double ZonaPresencia = 80;               // cm: alguien a menos de 80 cm activa la apertura
    var tiempoAbierta = TimeSpan.FromSeconds(4);   // espera abierta antes de cerrar sola
    DateTime abiertaDesde = DateTime.MinValue;
    while (!tk.IsCancellationRequested)
    {
        while (ordenes.TryDequeue(out var o)) p.Orden(o);
        bool presencia = p.Distancia < ZonaPresencia;
        p.Presencia = presencia;

        switch (p.Estado)
        {
            case "CERRADA":
                if (presencia || p.PedidoAbrir) p.Cambiar("ABRIENDO");
                break;
            case "ABRIENDO":
                p.Mover(+1);
                if (p.Posicion >= 100) { p.Cambiar("ABIERTA"); abiertaDesde = DateTime.Now; }
                break;
            case "ABIERTA":
                if (presencia || p.PedidoAbrir) abiertaDesde = DateTime.Now;   // mientras haya alguien, sigue abierta
                if (p.PedidoCerrar || DateTime.Now - abiertaDesde >= tiempoAbierta) p.Cambiar("CERRANDO");
                break;
            case "CERRANDO":
                if (presencia) { p.Cambiar("ABRIENDO"); p.Evento("Seguridad: persona detectada al cerrar, se vuelve a abrir"); break; }
                if (p.PedidoAbrir) { p.Cambiar("ABRIENDO"); break; }
                p.Mover(-1);
                if (p.Posicion <= 0) p.Cambiar("CERRADA");
                break;
            case "DETENIDA":
                break;   // paro de emergencia: el motor no se mueve hasta reanudar
        }
        tk.WaitHandle.WaitOne(50);
    }
}

// ====================================================================== HILO 3 · WEB
static void HiloWeb(Puerta p, ConcurrentQueue<string> ordenes, int puerto, CancellationToken tk)
{
    var srv = new HttpListener();
    srv.Prefixes.Add($"http://*:{puerto}/");
    srv.Start();
    tk.Register(() => { try { srv.Stop(); } catch { } });
    var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "index.html"));
    var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    while (!tk.IsCancellationRequested)
    {
        HttpListenerContext ctx;
        try { ctx = srv.GetContext(); } catch { break; }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var req = ctx.Request; byte[] r; string tipo = "application/json; charset=utf-8";
                if (req.Url!.AbsolutePath == "/") { r = Encoding.UTF8.GetBytes(html); tipo = "text/html; charset=utf-8"; }
                else if (req.Url.AbsolutePath == "/api/estado") r = JsonSerializer.SerializeToUtf8Bytes(p.Foto(), json);
                else if (req.Url.AbsolutePath == "/api/orden" && req.HttpMethod == "POST")
                {
                    var o = new StreamReader(req.InputStream).ReadToEnd().Trim().ToLowerInvariant();
                    var validas = new[] { "abrir", "cerrar", "detener", "persona", "mas", "menos" };
                    if (validas.Contains(o)) ordenes.Enqueue(o);
                    r = Encoding.UTF8.GetBytes(validas.Contains(o) ? "{\"ok\":true}" : "{\"ok\":false}");
                }
                else { ctx.Response.StatusCode = 404; r = Encoding.UTF8.GetBytes("{}"); }
                ctx.Response.ContentType = tipo;
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.OutputStream.Write(r);
                ctx.Response.Close();
            }
            catch { /* el navegador cerró la conexión */ }
        });
    }
}

// ====================================================================== ESTADO COMPARTIDO
// Lo usan los 3 hilos, por eso todo cambio se hace dentro de lock (operaciones cortas, sin E/S).
sealed class Puerta
{
    private readonly object _c = new();
    private readonly List<string> _eventos = new();
    private string _estado = "CERRADA", _antesDeDetener = "CERRADA";
    private double _posicion, _distancia = 300;
    private int _velocidad = 3;           // 1 (lenta) a 5 (rápida)
    private bool _presencia, _pedidoAbrir, _pedidoCerrar, _personaNueva;

    public string Estado { get { lock (_c) return _estado; } }
    public double Posicion { get { lock (_c) return _posicion; } }
    public double Distancia { get { lock (_c) return _distancia; } }
    public bool Presencia { set { lock (_c) _presencia = value; } }
    public bool PedidoAbrir { get { lock (_c) { var v = _pedidoAbrir; _pedidoAbrir = false; return v; } } }
    public bool PedidoCerrar { get { lock (_c) { var v = _pedidoCerrar; _pedidoCerrar = false; return v; } } }

    public void ActualizarSensor(double cm) { lock (_c) _distancia = Math.Max(2, cm); }
    public bool TomarPersonaNueva() { lock (_c) { var v = _personaNueva; _personaNueva = false; return v; } }

    /// <summary>Mueve la puerta: cada 50 ms avanza 0.5 % por nivel de velocidad (nivel 3 ≈ 3.3 s en abrir).</summary>
    public void Mover(int sentido) { lock (_c) _posicion = Math.Clamp(_posicion + sentido * 0.5 * _velocidad, 0, 100); }

    public void Cambiar(string nuevo)
    {
        lock (_c) { if (_estado == nuevo) return; _estado = nuevo; }
        Evento($"Puerta {nuevo}");
    }

    public void Evento(string texto)
    {
        lock (_c) { _eventos.Insert(0, $"{DateTime.Now:HH:mm:ss} {texto}"); if (_eventos.Count > 8) _eventos.RemoveAt(8); }
    }

    public void Orden(string o)
    {
        lock (_c)
        {
            switch (o)
            {
                case "abrir": if (_estado == "DETENIDA") _estado = _antesDeDetener; _pedidoAbrir = true; break;
                case "cerrar": if (_estado == "DETENIDA") _estado = _antesDeDetener; _pedidoCerrar = true; if (_estado == "ABRIENDO") _estado = "CERRANDO"; break;
                case "detener":
                    if (_estado == "DETENIDA") _estado = _antesDeDetener;
                    else { _antesDeDetener = _estado; _estado = "DETENIDA"; }
                    break;
                case "persona": _personaNueva = true; break;
                case "mas": _velocidad = Math.Min(5, _velocidad + 1); break;
                case "menos": _velocidad = Math.Max(1, _velocidad - 1); break;
            }
        }
        Evento(o switch { "persona" => "Llega una persona", "mas" or "menos" => "Velocidad " + Foto().Velocidad, _ => "Orden manual: " + o });
    }

    public record FotoPuerta(string Estado, double Posicion, double Distancia, bool Presencia, int Velocidad, string[] Eventos);
    public FotoPuerta Foto()
    {
        lock (_c) return new FotoPuerta(_estado, Math.Round(_posicion, 1), Math.Round(_distancia), _presencia, _velocidad, _eventos.ToArray());
    }
}
