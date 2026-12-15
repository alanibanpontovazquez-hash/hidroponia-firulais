using System.Security.Cryptography;
using System.Text;

namespace Hidroponia.CentroControl;

/// <summary>Credenciales y secretos. NUNCA se escriben en el código ni en el repositorio:
/// llegan como variables de entorno desde /etc/hidroponia/centro.env (dueño root, permisos 600),
/// que systemd carga con EnvironmentFile=.
///   CENTRO_PIN_SHA256 = sal:hash   (hash SHA-256 de sal+PIN; el PIN en claro no se guarda)
///   GITHUB_TOKEN      = token de acceso fino, solo para el repositorio del proyecto (Contents: read/write)
///   GITHUB_REPO       = usuario/repositorio
///   GITHUB_RAMA       = rama donde se suben los datos (datos)</summary>
public sealed class Credenciales
{
    private readonly byte[]? _sal, _hash;

    public string? GithubToken { get; }
    public string? GithubRepo { get; }
    public string GithubRama { get; }
    public int MinutosNube { get; }

    public Credenciales()
    {
        var pin = Environment.GetEnvironmentVariable("CENTRO_PIN_SHA256");
        if (pin?.Split(':') is [var s, var h] && h.Length == 64)
        {
            _sal = Encoding.UTF8.GetBytes(s);
            _hash = Convert.FromHexString(h);
        }
        GithubToken = Vacio(Environment.GetEnvironmentVariable("GITHUB_TOKEN"));
        GithubRepo = Vacio(Environment.GetEnvironmentVariable("GITHUB_REPO"));
        GithubRama = Vacio(Environment.GetEnvironmentVariable("GITHUB_RAMA")) ?? "datos";
        MinutosNube = int.TryParse(Environment.GetEnvironmentVariable("NUBE_MINUTOS"), out var m) ? Math.Clamp(m, 2, 60) : 5;
    }

    private static string? Vacio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public bool HayPin => _hash is not null;
    public bool HayNube => GithubToken is not null && GithubRepo is not null;

    /// <summary>Compara en tiempo constante para no dar pistas por lo que tarda la respuesta.</summary>
    public bool PinCorrecto(string pin)
    {
        if (_sal is null || _hash is null || pin.Length is < 4 or > 32) return false;
        var calculado = SHA256.HashData([.. _sal, .. Encoding.UTF8.GetBytes(pin)]);
        return CryptographicOperations.FixedTimeEquals(calculado, _hash);
    }
}

/// <summary>Sesiones de la página de control y bloqueo por intentos fallidos.
/// Varios hilos del servidor web atienden peticiones a la vez, por eso se protege con lock.
/// El lock solo cubre operaciones en memoria de microsegundos (nunca E/S), así que no frena nada.</summary>
public sealed class Sesiones
{
    public static readonly TimeSpan Duracion = TimeSpan.FromMinutes(30);
    private const int IntentosMaximos = 5;
    private static readonly TimeSpan Bloqueo = TimeSpan.FromMinutes(5);

    private readonly object _candado = new();
    private readonly Dictionary<string, (string Ip, DateTime Expira)> _tokens = new();
    private readonly Dictionary<string, (int Fallos, DateTime Hasta)> _fallos = new();

    /// <summary>Segundos que le faltan a una IP para poder volver a intentar (0 = puede).</summary>
    public int SegundosBloqueada(string ip)
    {
        lock (_candado)
            return _fallos.TryGetValue(ip, out var f) && f.Hasta > DateTime.Now ? (int)(f.Hasta - DateTime.Now).TotalSeconds + 1 : 0;
    }

    public void Fallo(string ip)
    {
        lock (_candado)
        {
            var f = _fallos.GetValueOrDefault(ip);
            int n = f.Hasta > DateTime.Now ? f.Fallos : f.Fallos % IntentosMaximos;
            n++;
            _fallos[ip] = (n, n >= IntentosMaximos ? DateTime.Now + Bloqueo : DateTime.MinValue);
        }
    }

    public string Crear(string ip)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        lock (_candado)
        {
            _fallos.Remove(ip);
            foreach (var viejo in _tokens.Where(t => t.Value.Expira < DateTime.Now).Select(t => t.Key).ToList()) _tokens.Remove(viejo);
            _tokens[token] = (ip, DateTime.Now + Duracion);
        }
        return token;
    }

    /// <summary>El token es válido, no ha expirado y viene de la misma IP que inició sesión.</summary>
    public bool Valida(string? token, string ip)
    {
        if (string.IsNullOrEmpty(token)) return false;
        lock (_candado)
        {
            if (!_tokens.TryGetValue(token, out var s) || s.Expira < DateTime.Now || s.Ip != ip) return false;
            _tokens[token] = (ip, DateTime.Now + Duracion);   // se renueva con cada uso
            return true;
        }
    }

    public void Cerrar(string? token)
    {
        if (token is null) return;
        lock (_candado) _tokens.Remove(token);
    }
}
