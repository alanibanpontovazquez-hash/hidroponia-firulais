using System.Net;
using System.Text;
using System.Text.Json;

namespace Hidroponia.CentroControl;

/// <summary>HILO 3 · Servidor web local para el hotspot (http://10.42.0.1:8080).
/// El hilo acepta conexiones; cada petición se atiende en el ThreadPool (máximo 8 a la vez) para que
/// un celular lento no detenga a los demás. Las peticiones solo LEEN las fotografías inmutables del
/// estado y DEJAN comandos en la cola del motor de reglas: nunca tocan GPIO, sensores ni la base.
///   GET  /              página de control responsiva
///   GET  /api/estado    estado completo + salud de los hilos (solo lectura, sin sesión)
///   POST /api/login     {"pin":"…"}  → token de sesión (30 min)
///   POST /api/control   {"actuador":"bomba|lamparas|todo","modo":"auto|on|off"}  (requiere sesión)
///   POST /api/logout</summary>
public sealed class HiloWeb : HiloBase
{
    private const int MaxSimultaneas = 8;
    private const int MaxCuerpo = 2048;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly HttpListener _servidor = new();
    private readonly SemaphoreSlim _cupo = new(MaxSimultaneas);
    private readonly Credenciales _cred;
    private readonly Sesiones _sesiones = new();
    private readonly string _carpeta;
    private readonly int _puerto;
    private Task<HttpListenerContext>? _pendiente;

    public HiloWeb(EstadoCompartido estado, Credenciales cred, int puerto)
        : base(estado, "3-web", $"Servidor web local del hotspot en el puerto {puerto}", 10)
    {
        _cred = cred;
        _puerto = puerto;
        _carpeta = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        _servidor.Prefixes.Add($"http://*:{puerto}/");
    }

    protected override void AlIniciar()
    {
        _servidor.Start();
        Token.Register(() => { try { _servidor.Stop(); } catch { } });
        Estado.Anotar("web", $"Servidor de control escuchando en el puerto {_puerto}" + (_cred.HayPin ? "" : " (SIN PIN: el control manual está desactivado)"));
    }

    protected override void Vuelta()
    {
        _pendiente ??= _servidor.GetContextAsync();
        // Espera conexiones como máximo 2 s; así el hilo late aunque nadie entre a la página
        if (!_pendiente.Wait(TimeSpan.FromSeconds(2), Token)) return;
        var ctx = _pendiente.Result;
        _pendiente = null;

        if (!_cupo.Wait(0))
        {
            Responder(ctx, 503, new { error = "Servidor ocupado, intenta de nuevo" });
            return;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { Atender(ctx); }
            catch (Exception ex) { Info.Error(ex.Message); try { Responder(ctx, 500, new { error = "Error interno" }); } catch { } }
            finally { _cupo.Release(); }
        });
    }

    private void Atender(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        string ruta = req.Url?.AbsolutePath ?? "/";
        string ip = req.RemoteEndPoint?.Address.ToString() ?? "?";

        switch (req.HttpMethod, ruta)
        {
            case ("GET", "/" or "/index.html"):
                Archivo(ctx, "index.html", "text/html; charset=utf-8");
                return;
            case ("GET", "/api/estado"):
                Responder(ctx, 200, Fotografia());
                return;
            case ("POST", "/api/login"):
                Login(ctx, ip);
                return;
            case ("POST", "/api/logout"):
                _sesiones.Cerrar(TokenDe(req));
                Responder(ctx, 200, new { ok = true });
                return;
            case ("POST", "/api/control"):
                Control(ctx, ip);
                return;
            default:
                Responder(ctx, 404, new { error = "No existe" });
                return;
        }
    }

    private object Fotografia()
    {
        var e = Estado.Estado;
        return new
        {
            servidor = DateTime.Now.ToString("s"),
            encendidoDesde = Estado.Inicio.ToString("s"),
            controlDisponible = _cred.HayPin,
            nube = new { configurada = _cred.HayNube, repo = _cred.GithubRepo, ultima = Estado.UltimaNube },
            hilos = Estado.ResumenHilos(),
            datos = e?.Datos
        };
    }

    private void Login(HttpListenerContext ctx, string ip)
    {
        if (!_cred.HayPin) { Responder(ctx, 403, new { error = "Control manual desactivado: falta configurar el PIN" }); return; }
        int espera = _sesiones.SegundosBloqueada(ip);
        if (espera > 0) { Responder(ctx, 429, new { error = $"Demasiados intentos. Espera {espera} s" }); return; }

        var cuerpo = LeerJson(ctx.Request);
        string pin = cuerpo?.TryGetProperty("pin", out var p) == true ? p.GetString() ?? "" : "";
        if (!_cred.PinCorrecto(pin))
        {
            _sesiones.Fallo(ip);
            Estado.Anotar("seguridad", $"PIN incorrecto desde {ip}");
            Thread.Sleep(400);                                 // frena los intentos por fuerza bruta
            Responder(ctx, 401, new { error = "PIN incorrecto" });
            return;
        }
        var token = _sesiones.Crear(ip);
        Estado.Anotar("seguridad", $"Inicio de sesión de operador desde {ip}");
        Responder(ctx, 200, new { token, minutos = (int)Sesiones.Duracion.TotalMinutes });
    }

    private void Control(HttpListenerContext ctx, string ip)
    {
        if (!_sesiones.Valida(TokenDe(ctx.Request), ip)) { Responder(ctx, 401, new { error = "Inicia sesión con el PIN" }); return; }
        var cuerpo = LeerJson(ctx.Request);
        string actuador = cuerpo?.TryGetProperty("actuador", out var a) == true ? a.GetString() ?? "" : "";
        string modoTxt = cuerpo?.TryGetProperty("modo", out var m) == true ? m.GetString() ?? "" : "";
        ModoActuador? modo = modoTxt switch { "auto" => ModoActuador.Automatico, "on" => ModoActuador.Encendido, "off" => ModoActuador.Apagado, _ => null };
        if (actuador is not ("bomba" or "lamparas" or "todo") || modo is null)
        {
            Responder(ctx, 400, new { error = "Actuador o modo no válido" });
            return;
        }
        Estado.Comandos.Enqueue(new Comando(actuador, modo.Value, "operador", ip, DateTime.Now));
        Responder(ctx, 202, new { ok = true, mensaje = "Orden enviada al motor de reglas (se aplica en menos de 1 s)" });
    }

    private static string? TokenDe(HttpListenerRequest req)
    {
        var h = req.Headers["Authorization"];
        return h is not null && h.StartsWith("Bearer ", StringComparison.Ordinal) ? h[7..].Trim() : null;
    }

    private static JsonElement? LeerJson(HttpListenerRequest req)
    {
        if (!req.HasEntityBody || req.ContentLength64 > MaxCuerpo) return null;
        using var lector = new StreamReader(req.InputStream, Encoding.UTF8);
        var texto = lector.ReadToEnd();
        if (texto.Length > MaxCuerpo) return null;
        try { return JsonDocument.Parse(texto).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    private void Archivo(HttpListenerContext ctx, string nombre, string tipo)
    {
        var ruta = Path.Combine(_carpeta, nombre);
        if (!File.Exists(ruta)) { Responder(ctx, 404, new { error = "Falta wwwroot/" + nombre }); return; }
        var bytes = File.ReadAllBytes(ruta);
        Encabezados(ctx.Response, tipo);
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    private static void Responder(HttpListenerContext ctx, int codigo, object cuerpo)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(cuerpo, Json);
        Encabezados(ctx.Response, "application/json; charset=utf-8");
        ctx.Response.StatusCode = codigo;
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    /// <summary>Encabezados de seguridad: sin caché, sin incrustar la página en otros sitios y
    /// sin cargar scripts externos (todo se sirve desde la Raspberry, funciona sin internet).</summary>
    private static void Encabezados(HttpListenerResponse r, string tipo)
    {
        r.ContentType = tipo;
        r.Headers["Cache-Control"] = "no-store";
        r.Headers["X-Content-Type-Options"] = "nosniff";
        r.Headers["X-Frame-Options"] = "DENY";
        r.Headers["Referrer-Policy"] = "no-referrer";
        r.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data:";
    }

    protected override void AlTerminar()
    {
        try { _servidor.Close(); } catch { }
    }
}
