// Datos que comparten los 4 hilos del centro de control.
//
// Regla principal de concurrencia: CADA RECURSO TIENE UN SOLO DUEÑO.
//   · Hilo de sensores      → único que toca 1-Wire, IIO (DHT22) e I2C (BH1750 y ADS1115)
//   · Hilo de reglas        → único que toca los GPIO de salida (relevadores y semáforos)
//   · Hilo de sincronización→ único que abre la base SQLite y escribe archivos / la nube
//   · Hilo web              → solo LEE fotografías del estado y DEJA comandos en una cola
//
// Los hilos se pasan información con tres mecanismos que no bloquean la operación:
//   1. Canal acotado (Channel) sensores → reglas: si las reglas se atrasan se descarta la
//      lectura más vieja (DropOldest); el hilo de sensores nunca se queda esperando.
//   2. "Fotografías" inmutables (records) publicadas con Volatile.Write: quien lee recibe un
//      objeto completo y coherente, sin candados y sin ver datos a medio actualizar.
//   3. Colas concurrentes (ConcurrentQueue) para comandos manuales y eventos.
// Solo hay un lock, en Sesiones (Seguridad.cs), y protege un diccionario pequeño en memoria.

using System.Collections.Concurrent;
using System.Threading.Channels;
using Hidroponia.Dominio;

namespace Hidroponia.CentroControl;

/// <summary>Rango de la tabla parametros de la página :5001: mínimo · ideal desde · ideal hasta · máximo.</summary>
public sealed record RangoWeb(double Min, double IdealMin, double IdealMax, double Max);

/// <summary>Una vuelta completa del hilo de sensores (inmutable).</summary>
public sealed record LecturaSensores(
    DateTime Fecha,
    IReadOnlyDictionary<Magnitud, double> Valores,
    IReadOnlyDictionary<Magnitud, string> Errores,
    double? NivelVolts,
    string? ErrorNivel,
    bool HayDs18b20, bool HayDht22, bool HayBh1750, bool HayNivel,
    int FallasAgua, int FallasAire, int FallasLuz);

/// <summary>Configuración vigente. La recarga el hilo de sincronización desde SQLite cada 30 s
/// y la publica completa; el hilo de reglas siempre ve una versión entera, nunca una mezcla.</summary>
public sealed record Configuracion(
    Cultivo Cultivo,
    string? PlantaWeb,
    IReadOnlyDictionary<string, RangoWeb> Rangos,
    double NivelSeco, double NivelLleno, bool NivelCalibrado,
    double? HorasLuzFijas, double InicioLuz, int BombaDia, int BombaNoche);

public enum ModoActuador { Automatico, Encendido, Apagado }

/// <summary>Orden manual que llega desde la página de control (hotspot).</summary>
public sealed record Comando(string Actuador, ModoActuador Modo, string Usuario, string Ip, DateTime Fecha);

/// <summary>Algo que vale la pena guardar en la bitácora (tabla eventos_centro).</summary>
public sealed record Evento(DateTime Fecha, string Tipo, string Detalle);

/// <summary>Fila que el hilo de sincronización guarda en la tabla registros.</summary>
public sealed record Registro(
    DateTime Fecha, double? TempAgua, double? TempAire, double? Humedad, double? Luz, double? NivelAgua,
    string Etapa, string? EstadoGeneral, string? Led, bool Bomba, bool Lamparas);

/// <summary>Resultado de una vuelta del motor de reglas (inmutable).</summary>
public sealed record EstadoSistema(
    DateTime Fecha,
    Dictionary<string, object?> Datos,      // mismo formato que datos.json del panel anterior
    Registro Registro,
    ModoActuador ModoBomba, ModoActuador ModoLamparas,
    DateTime? ManualHasta);

/// <summary>Estado de un hilo para el vigilante y las páginas. Los campos se cambian con Interlocked.</summary>
public sealed class InfoHilo
{
    public string Nombre { get; }
    public string Descripcion { get; }
    public int SegundosMaximos { get; }
    private long _ultimoLatido = DateTime.Now.Ticks;
    private long _vueltas, _errores;
    private string? _ultimoError;

    public InfoHilo(string nombre, string descripcion, int segundosMaximos)
    {
        Nombre = nombre; Descripcion = descripcion; SegundosMaximos = segundosMaximos;
    }

    public void Latir() { Interlocked.Exchange(ref _ultimoLatido, DateTime.Now.Ticks); Interlocked.Increment(ref _vueltas); }
    public void Error(string mensaje) { Interlocked.Increment(ref _errores); Volatile.Write(ref _ultimoError, mensaje); }

    public DateTime UltimoLatido => new(Interlocked.Read(ref _ultimoLatido));
    public long Vueltas => Interlocked.Read(ref _vueltas);
    public long Errores => Interlocked.Read(ref _errores);
    public string? UltimoError => Volatile.Read(ref _ultimoError);
    public bool Activo => (DateTime.Now - UltimoLatido).TotalSeconds <= SegundosMaximos;

    public object Resumen() => new
    {
        nombre = Nombre, descripcion = Descripcion, activo = Activo,
        ultimoLatido = UltimoLatido.ToString("s"), vueltas = Vueltas, errores = Errores, ultimoError = UltimoError
    };
}

/// <summary>Punto de encuentro de los hilos. Todo lo que hay aquí es seguro para varios hilos.</summary>
public sealed class EstadoCompartido
{
    private LecturaSensores? _lectura;
    private EstadoSistema? _estado;
    private Configuracion _config;
    private IReadOnlyList<object> _historial = Array.Empty<object>();
    private string? _ultimaNube;

    public EstadoCompartido(Configuracion inicial, bool simulado)
    {
        _config = inicial;
        Simulado = simulado;
    }

    public bool Simulado { get; }
    public DateTime Inicio { get; } = DateTime.Now;

    /// <summary>Sensores → reglas. Capacidad 4; si se llena se tira la más vieja.</summary>
    public Channel<LecturaSensores> CanalLecturas { get; } = Channel.CreateBounded<LecturaSensores>(
        new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });

    /// <summary>Web → reglas. Órdenes manuales de bomba y lámparas.</summary>
    public ConcurrentQueue<Comando> Comandos { get; } = new();

    /// <summary>Cualquier hilo → sincronización. Bitácora que se guarda en SQLite.</summary>
    public ConcurrentQueue<Evento> Eventos { get; } = new();

    public ConcurrentDictionary<string, InfoHilo> Hilos { get; } = new();

    public LecturaSensores? UltimaLectura => Volatile.Read(ref _lectura);
    public void Publicar(LecturaSensores l) => Volatile.Write(ref _lectura, l);

    public EstadoSistema? Estado => Volatile.Read(ref _estado);
    public void Publicar(EstadoSistema e) => Volatile.Write(ref _estado, e);

    public Configuracion Config => Volatile.Read(ref _config);
    public void Publicar(Configuracion c) => Volatile.Write(ref _config, c);

    public IReadOnlyList<object> Historial => Volatile.Read(ref _historial);
    public void PublicarHistorial(IReadOnlyList<object> h) => Volatile.Write(ref _historial, h);

    /// <summary>Resultado de la última subida a la nube (texto para las páginas).</summary>
    public string? UltimaNube { get => Volatile.Read(ref _ultimaNube); set => Volatile.Write(ref _ultimaNube, value); }

    public InfoHilo Registrar(string nombre, string descripcion, int segundosMaximos)
        => Hilos.GetOrAdd(nombre, _ => new InfoHilo(nombre, descripcion, segundosMaximos));

    public void Anotar(string tipo, string detalle)
    {
        Eventos.Enqueue(new Evento(DateTime.Now, tipo, detalle));
        while (Eventos.Count > 500 && Eventos.TryDequeue(out _)) { }   // límite por si la BD no responde
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {tipo}: {detalle}");
    }

    public object ResumenHilos() => Hilos.Values.OrderBy(h => h.Nombre).Select(h => h.Resumen()).ToList();
}
