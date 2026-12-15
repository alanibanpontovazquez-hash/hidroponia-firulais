// EDITOR DE FIGURAS GEOMÉTRICAS con bindeo de datos · Computación gráfica (SCD-1027T02CE01A02)
// Aguilar Mérida Eric Alexander · Equipo 8 · TESE
//
// Servidor en C# (HttpListener) que entrega la interfaz gráfica y guarda las figuras:
//   GET  /               → interfaz (SVG + panel de propiedades enlazado al modelo)
//   GET  /api/figuras    → lista de figuras guardada (figuras.json)
//   PUT  /api/figuras    → guarda la lista (valida tipo y rangos antes de escribir)
//   GET  /api/datos      → datos del rack para el bindeo: los toma del control del rack (:8091)
//                          o, si no está corriendo, genera datos simulados
//
//   dotnet run                    → http://localhost:8092  (en la Raspberry: http://10.42.0.1:8092)
//   dotnet run -- --puerto 8093

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hidroponia.Figuras;

int puerto = args.SkipWhile(a => a != "--puerto").Skip(1).Select(int.Parse).FirstOrDefault(8092);
string archivo = Path.Combine(AppContext.BaseDirectory, "figuras.json");
var almacen = new Almacen(archivo);
var datos = new FuenteDatos(Environment.GetEnvironmentVariable("RACK_URL") ?? "http://localhost:8091/api/estado");

var srv = new HttpListener();
srv.Prefixes.Add($"http://*:{puerto}/");
srv.Start();
Console.WriteLine($"Editor de figuras en http://localhost:{puerto}  (celular: http://10.42.0.1:{puerto})");
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); srv.Stop(); };
using var alTerminar = System.Runtime.InteropServices.PosixSignalRegistration.Create(
    System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; cts.Cancel(); srv.Stop(); });

while (!cts.IsCancellationRequested)
{
    HttpListenerContext ctx;
    try { ctx = srv.GetContext(); } catch { break; }
    ThreadPool.QueueUserWorkItem(async _ =>
    {
        var q = ctx.Request;
        try
        {
            switch (q.HttpMethod, q.Url!.AbsolutePath)
            {
                case ("GET", "/"):
                    Enviar(ctx, 200, await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")), "text/html; charset=utf-8");
                    break;
                case ("GET", "/api/figuras"):
                    Enviar(ctx, 200, almacen.LeerJson(), "application/json");
                    break;
                case ("PUT", "/api/figuras"):
                    var cuerpo = await new StreamReader(q.InputStream).ReadToEndAsync();
                    var (ok, msg) = almacen.Guardar(cuerpo);
                    Enviar(ctx, ok ? 200 : 400, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok, mensaje = msg })), "application/json");
                    break;
                case ("GET", "/api/datos"):
                    Enviar(ctx, 200, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(await datos.Leer())), "application/json");
                    break;
                default:
                    Enviar(ctx, 404, "{}"u8.ToArray(), "application/json");
                    break;
            }
        }
        catch (Exception ex)
        {
            try { Enviar(ctx, 500, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = false, mensaje = ex.Message })), "application/json"); } catch { }
        }
    });
}
Console.WriteLine("Editor detenido.");

static void Enviar(HttpListenerContext ctx, int codigo, byte[] cuerpo, string tipo)
{
    ctx.Response.StatusCode = codigo;
    ctx.Response.ContentType = tipo;
    ctx.Response.Headers["Cache-Control"] = "no-store";
    ctx.Response.OutputStream.Write(cuerpo);
    ctx.Response.Close();
}

namespace Hidroponia.Figuras
{
    /// <summary>Una figura del lienzo. El mismo modelo que usa la página (bindeo de datos).</summary>
    public sealed record Figura(
        string Id, string Tipo, double X, double Y, double Ancho, double Alto, double Angulo,
        string Relleno, string Borde, double Opacidad, string Vinculo, int Z);

    /// <summary>Guarda las figuras en figuras.json. Un lock evita que dos guardados se mezclen.</summary>
    public sealed class Almacen(string archivo)
    {
        public static readonly string[] Tipos = { "rectangulo", "circulo", "triangulo", "hexagono", "estrella" };
        public static readonly string[] Vinculos = { "ninguno", "nivel", "temperatura", "luz" };
        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        private readonly object _c = new();

        public byte[] LeerJson()
        {
            lock (_c) return File.Exists(archivo) ? File.ReadAllBytes(archivo) : "[]"u8.ToArray();
        }

        public (bool, string) Guardar(string json)
        {
            List<Figura>? lista;
            try { lista = JsonSerializer.Deserialize<List<Figura>>(json, Json); }
            catch (JsonException) { return (false, "JSON inválido"); }
            if (lista is null || lista.Count > 200) return (false, "Lista vacía o con más de 200 figuras");
            foreach (var f in lista)
            {
                if (!Tipos.Contains(f.Tipo)) return (false, $"Tipo desconocido: {f.Tipo}");
                if (!Vinculos.Contains(f.Vinculo)) return (false, $"Vínculo desconocido: {f.Vinculo}");
                if (f.Ancho is < 5 or > 2000 || f.Alto is < 5 or > 2000) return (false, "Tamaño fuera de rango (5 a 2000)");
                if (!EsColor(f.Relleno) || !EsColor(f.Borde)) return (false, "Color inválido");
            }
            lock (_c)
            {
                var tmp = archivo + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(lista, Json));
                File.Move(tmp, archivo, overwrite: true);          // escritura atómica
            }
            return (true, $"{lista.Count} figuras guardadas");
        }

        private static bool EsColor(string c) => c.Length == 7 && c[0] == '#' && c.Skip(1).All(Uri.IsHexDigit);
    }

    /// <summary>Datos para vincular figuras: del control del rack si responde, si no, simulados.</summary>
    public sealed class FuenteDatos(string url)
    {
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMilliseconds(800) };

        public async Task<object> Leer()
        {
            try
            {
                using var doc = JsonDocument.Parse(await _http.GetStringAsync(url));
                var r = doc.RootElement;
                double? N(string p) => r.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
                return new { origen = "rack", nivel = N("nivel"), temperatura = N("tempAire"), luz = N("lux") };
            }
            catch
            {
                double t = DateTime.Now.TimeOfDay.TotalSeconds;
                return new
                {
                    origen = "simulado",
                    nivel = Math.Round(55 + 35 * Math.Sin(t / 9), 1),
                    temperatura = Math.Round(23 + 4 * Math.Sin(t / 13), 1),
                    luz = Math.Round(9000 + 6000 * Math.Sin(t / 7), 0)
                };
            }
        }
    }
}
