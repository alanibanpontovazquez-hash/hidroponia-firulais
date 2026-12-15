using System.Globalization;
using System.Text.Json;
using Hidroponia.Dominio;
using Microsoft.Data.Sqlite;

namespace Hidroponia.CentroControl;

/// <summary>HILO 4 · Sincronización.
/// Es el ÚNICO hilo que abre ~/hidroponia.db, así que SQLite nunca recibe escrituras de dos
/// hilos a la vez. Cada segundo revisa qué toca:
///   · cada 3 s   escribe /var/www/html/api/datos.json (lo leen las páginas :80 y :5001)
///   · cada 30 s  guarda la fila en «registros», pasa la bitácora a «eventos_centro»,
///                recarga los rangos/calibración que se editan en la página :5001 y el historial
///   · cada N min sube el estado y el ciclo de vida a GitHub (la web en la nube)
/// La subida a la nube corre en una tarea aparte con tiempo límite: si no hay internet, el
/// guardado local sigue a tiempo y se reintenta después, esperando cada vez más (hasta 30 min).</summary>
public sealed class HiloSincronizacion : HiloBase
{
    private const string FormatoFecha = "yyyy-MM-dd HH:mm:ss";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly JsonSerializerOptions JsonOpc = new() { WriteIndented = false };

    private readonly string _rutaBd, _carpetaWeb;
    private readonly Credenciales _cred;
    private readonly DateOnly? _siembraFija;
    private readonly Configuracion _base;
    private SqliteConnection? _bd;
    private NubeGithub? _nube;
    private DateTime _ultJson = DateTime.MinValue, _ultBd = DateTime.MinValue, _ultNube = DateTime.MinValue;
    private DateTime _registroGuardado = DateTime.MinValue;
    private int _subiendo;                     // 1 mientras hay una subida a la nube en curso (Interlocked)
    private int _fallasNube;
    private Task? _tareaNube;

    public HiloSincronizacion(EstadoCompartido estado, Credenciales cred, string rutaBd, string carpetaWeb, DateOnly? siembraFija)
        : base(estado, "4-sincronizacion", "SQLite, datos.json, configuración y nube (GitHub)", 15)
    {
        _cred = cred; _rutaBd = rutaBd; _carpetaWeb = carpetaWeb; _siembraFija = siembraFija;
        _base = estado.Config;
    }

    protected override void AlIniciar()
    {
        Directory.CreateDirectory(_carpetaWeb);
        _bd = new SqliteConnection($"Data Source={_rutaBd};Default Timeout=10");
        _bd.Open();
        Ejecutar(@"
            PRAGMA journal_mode = WAL;
            PRAGMA busy_timeout = 5000;
            CREATE TABLE IF NOT EXISTS registros (
                id INTEGER PRIMARY KEY AUTOINCREMENT, fecha TEXT NOT NULL,
                temp_agua REAL, temp_aire REAL, humedad REAL, luz REAL,
                etapa TEXT, estado_general TEXT, led TEXT, bomba INTEGER, lamparas INTEGER);
            CREATE INDEX IF NOT EXISTS idx_registros_fecha ON registros (fecha);
            CREATE TABLE IF NOT EXISTS config (clave TEXT PRIMARY KEY, valor TEXT);
            CREATE TABLE IF NOT EXISTS eventos_centro (
                id INTEGER PRIMARY KEY AUTOINCREMENT, fecha TEXT NOT NULL, tipo TEXT NOT NULL, detalle TEXT);
            CREATE INDEX IF NOT EXISTS idx_eventos_centro_fecha ON eventos_centro (fecha);");
        if (!Columnas("registros").Contains("nivel_agua")) Ejecutar("ALTER TABLE registros ADD COLUMN nivel_agua REAL");

        CargarConfiguracion();
        Estado.PublicarHistorial(Historial());
        if (_cred.HayNube)
        {
            _nube = new NubeGithub(_cred.GithubToken!, _cred.GithubRepo!, _cred.GithubRama);
            Estado.Anotar("nube", $"Sincronización con GitHub activa: {_cred.GithubRepo} (rama {_cred.GithubRama}) cada {_cred.MinutosNube} min");
        }
        else Estado.Anotar("nube", "Sin GITHUB_TOKEN/GITHUB_REPO: la web en la nube no se actualizará");
    }

    protected override void Vuelta()
    {
        var ahora = DateTime.Now;
        if ((ahora - _ultBd).TotalSeconds >= 30)
        {
            _ultBd = ahora;
            Guardar();
            GuardarEventos();
            CargarConfiguracion();
            Estado.PublicarHistorial(Historial());
        }
        if ((ahora - _ultJson).TotalSeconds >= 3)
        {
            _ultJson = ahora;
            EscribirDatosJson();
        }
        int espera = _cred.MinutosNube * (1 << Math.Min(Volatile.Read(ref _fallasNube), 3));   // 5, 10, 20, 40 → máx. 30
        if (_nube is not null && (ahora - _ultNube).TotalMinutes >= Math.Min(espera, 30) && Estado.Estado is not null)
        {
            _ultNube = ahora;
            SubirNube();
        }
        Dormir(TimeSpan.FromSeconds(1));
    }

    // ------------------------------------------------------------------ SQLite
    private void Ejecutar(string sql)
    {
        using var c = _bd!.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    private HashSet<string> Columnas(string tabla)
    {
        var res = new HashSet<string>();
        using var c = _bd!.CreateCommand();
        c.CommandText = $"PRAGMA table_info({tabla})";
        using var r = c.ExecuteReader();
        while (r.Read()) res.Add(r.GetString(1));
        return res;
    }

    private bool TablaExiste(string nombre)
    {
        using var c = _bd!.CreateCommand();
        c.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$n";
        c.Parameters.AddWithValue("$n", nombre);
        return c.ExecuteScalar() is not null;
    }

    private static object V(double? v) => v.HasValue ? v.Value : DBNull.Value;

    private void Guardar()
    {
        var e = Estado.Estado;
        if (e is null || e.Registro.Fecha <= _registroGuardado) return;
        var r = e.Registro;
        using var c = _bd!.CreateCommand();
        c.CommandText = @"INSERT INTO registros (fecha, temp_agua, temp_aire, humedad, luz, nivel_agua, etapa, estado_general, led, bomba, lamparas)
                          VALUES ($f, $ta, $tai, $h, $l, $n, $e, $g, $led, $b, $lm)";
        c.Parameters.AddWithValue("$f", r.Fecha.ToString(FormatoFecha, Inv));
        c.Parameters.AddWithValue("$ta", V(r.TempAgua));
        c.Parameters.AddWithValue("$tai", V(r.TempAire));
        c.Parameters.AddWithValue("$h", V(r.Humedad));
        c.Parameters.AddWithValue("$l", V(r.Luz));
        c.Parameters.AddWithValue("$n", V(r.NivelAgua));
        c.Parameters.AddWithValue("$e", r.Etapa);
        c.Parameters.AddWithValue("$g", (object?)r.EstadoGeneral ?? DBNull.Value);
        c.Parameters.AddWithValue("$led", (object?)r.Led ?? DBNull.Value);
        c.Parameters.AddWithValue("$b", r.Bomba ? 1 : 0);
        c.Parameters.AddWithValue("$lm", r.Lamparas ? 1 : 0);
        c.ExecuteNonQuery();
        _registroGuardado = r.Fecha;
    }

    private void GuardarEventos()
    {
        if (Estado.Eventos.IsEmpty) return;
        using var tx = _bd!.BeginTransaction();
        while (Estado.Eventos.TryDequeue(out var ev))
        {
            using var c = _bd.CreateCommand();
            c.Transaction = tx;
            c.CommandText = "INSERT INTO eventos_centro (fecha, tipo, detalle) VALUES ($f, $t, $d)";
            c.Parameters.AddWithValue("$f", ev.Fecha.ToString(FormatoFecha, Inv));
            c.Parameters.AddWithValue("$t", ev.Tipo);
            c.Parameters.AddWithValue("$d", ev.Detalle);
            c.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Lee la planta, la siembra, los rangos y la calibración que se editan en la
    /// página :5001 y publica una Configuracion nueva completa (el motor de reglas la toma en su
    /// siguiente vuelta, sin candados).</summary>
    private void CargarConfiguracion()
    {
        var actual = Estado.Config;
        var rangos = new Dictionary<string, RangoWeb>();
        string? plantaWeb = actual.PlantaWeb;
        var cultivo = actual.Cultivo;
        double seco = actual.NivelSeco, lleno = actual.NivelLleno;
        bool calibrado = false;
        try
        {
            if (TablaExiste("parametros") && TablaExiste("cultivo_actual") && TablaExiste("plantas"))
            {
                using (var c = _bd!.CreateCommand())
                {
                    c.CommandText = @"SELECT pa.variable, pa.minimo, pa.ideal_min, pa.ideal_max, pa.maximo
                                      FROM parametros pa JOIN cultivo_actual ca ON ca.planta_id = pa.planta_id WHERE ca.id = 1";
                    using var r = c.ExecuteReader();
                    while (r.Read())
                        if (!r.IsDBNull(1) && !r.IsDBNull(2) && !r.IsDBNull(3) && !r.IsDBNull(4))
                            rangos[r.GetString(0)] = new RangoWeb(r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4));
                }
                using (var c = _bd!.CreateCommand())
                {
                    c.CommandText = @"SELECT pl.nombre, ca.fecha_siembra, ca.num_plantas
                                      FROM cultivo_actual ca JOIN plantas pl ON pl.id = ca.planta_id WHERE ca.id = 1";
                    using var r = c.ExecuteReader();
                    if (r.Read())
                    {
                        plantaWeb = r.GetString(0);
                        int n = r.IsDBNull(2) ? 12 : r.GetInt32(2);
                        var f = _siembraFija ?? (DateOnly.TryParse(r.GetString(1), Inv, out var fw) ? fw : cultivo.FechaSiembra);
                        if (f != cultivo.FechaSiembra || n != cultivo.NumeroPlantas)
                            cultivo = new Cultivo("rack-1", cultivo.Planta, f, n, "Rack NFT de 3 niveles");
                    }
                }
            }
            using (var c = _bd!.CreateCommand())
            {
                c.CommandText = "SELECT clave, valor FROM config WHERE clave IN ('nivel_seco_v', 'nivel_lleno_v')";
                using var r = c.ExecuteReader();
                int n = 0;
                while (r.Read())
                {
                    if (!double.TryParse(r.GetString(1), NumberStyles.Float, Inv, out var v)) continue;
                    if (r.GetString(0) == "nivel_seco_v") seco = v; else lleno = v;
                    n++;
                }
                calibrado = n == 2 && lleno - seco >= 0.05;
            }
        }
        catch (SqliteException ex) { Info.Error(ex.Message); return; }   // se queda la configuración anterior

        Estado.Publicar(actual with
        {
            Cultivo = cultivo, PlantaWeb = plantaWeb, Rangos = rangos,
            NivelSeco = seco, NivelLleno = lleno, NivelCalibrado = calibrado
        });
    }

    /// <summary>Últimas 24 h en promedios de 5 minutos, para la gráfica de las páginas locales.</summary>
    private List<object> Historial()
    {
        var lista = new List<object>();
        using var c = _bd!.CreateCommand();
        c.CommandText = @"
            SELECT MIN(fecha), AVG(temp_agua), AVG(temp_aire), AVG(humedad), AVG(luz), AVG(nivel_agua)
            FROM registros WHERE fecha >= $desde
            GROUP BY strftime('%Y-%m-%d %H', fecha), CAST(strftime('%M', fecha) AS INTEGER) / 5
            ORDER BY 1";
        c.Parameters.AddWithValue("$desde", DateTime.Now.AddDays(-1).ToString(FormatoFecha, Inv));
        using var r = c.ExecuteReader();
        double? L(int i, int d) => r.IsDBNull(i) ? null : Math.Round(r.GetDouble(i), d);
        while (r.Read())
            lista.Add(new
            {
                t = DateTime.ParseExact(r.GetString(0), FormatoFecha, Inv).ToString("s", Inv),
                temperaturaAgua = L(1, 1), temperaturaAire = L(2, 1), humedad = L(3, 1), luz = L(4, 0), nivelAgua = L(5, 0)
            });
        return lista;
    }

    /// <summary>Ciclo de vida para la nube: un punto por hora (14 días) y un resumen por día desde la siembra.</summary>
    private object CicloDeVida(Configuracion cfg)
    {
        var porHora = new List<object>();
        var porDia = new List<object>();
        using (var c = _bd!.CreateCommand())
        {
            c.CommandText = @"
                SELECT strftime('%Y-%m-%dT%H:00:00', fecha), AVG(temp_agua), AVG(temp_aire), AVG(humedad), AVG(luz), AVG(nivel_agua)
                FROM registros WHERE fecha >= $desde GROUP BY 1 ORDER BY 1";
            c.Parameters.AddWithValue("$desde", DateTime.Now.AddDays(-14).ToString(FormatoFecha, Inv));
            using var r = c.ExecuteReader();
            double? L(int i, int d) => r.IsDBNull(i) ? null : Math.Round(r.GetDouble(i), d);
            while (r.Read())
                porHora.Add(new { t = r.GetString(0), agua = L(1, 1), aire = L(2, 1), humedad = L(3, 0), luz = L(4, 0), nivel = L(5, 0) });
        }
        using (var c = _bd!.CreateCommand())
        {
            c.CommandText = @"
                SELECT date(fecha), MIN(temp_agua), MAX(temp_agua), MIN(temp_aire), MAX(temp_aire), AVG(humedad), MAX(luz),
                       SUM(bomba) * 30.0 / 60, SUM(lamparas) * 30.0 / 3600, COUNT(*),
                       SUM(CASE WHEN estado_general = 'verde' THEN 1 ELSE 0 END)
                FROM registros WHERE fecha >= $siembra GROUP BY 1 ORDER BY 1";
            c.Parameters.AddWithValue("$siembra", cfg.Cultivo.FechaSiembra.ToString("yyyy-MM-dd", Inv));
            using var r = c.ExecuteReader();
            double? L(int i, int d) => r.IsDBNull(i) ? null : Math.Round(r.GetDouble(i), d);
            while (r.Read())
            {
                var fecha = DateOnly.ParseExact(r.GetString(0), "yyyy-MM-dd", Inv);
                int total = r.GetInt32(9);
                porDia.Add(new
                {
                    fecha = r.GetString(0),
                    dia = cfg.Cultivo.DiasDesdeSiembra(fecha),
                    etapa = cfg.Cultivo.EtapaActual(fecha).Nombre,
                    aguaMin = L(1, 1), aguaMax = L(2, 1), aireMin = L(3, 1), aireMax = L(4, 1),
                    humedad = L(5, 0), luzMax = L(6, 0),
                    minutosBomba = L(7, 0), horasLuz = L(8, 1),
                    porcentajeIdeal = total == 0 ? 0 : Math.Round(r.GetInt32(10) * 100.0 / total)
                });
            }
        }
        return new { generado = DateTime.Now.ToString("s", Inv), porHora, porDia };
    }

    // ------------------------------------------------------------------ Archivos
    private void EscribirDatosJson()
    {
        var e = Estado.Estado;
        if (e is null) return;
        var datos = new Dictionary<string, object?>(e.Datos)
        {
            ["historial"] = Estado.Historial,
            ["hilos"] = Estado.ResumenHilos(),
            ["nube"] = new { configurada = _cred.HayNube, ultima = Estado.UltimaNube }
        };
        EscribirAtomico(Path.Combine(_carpetaWeb, "datos.json"), JsonSerializer.Serialize(datos, JsonOpc));
    }

    /// <summary>Se escribe un .tmp y se renombra: quien lee el archivo nunca lo ve a medias.</summary>
    private static void EscribirAtomico(string ruta, string contenido)
    {
        var tmp = ruta + ".tmp";
        File.WriteAllText(tmp, contenido);
        File.Move(tmp, ruta, true);
    }

    // ------------------------------------------------------------------ Nube
    private void SubirNube()
    {
        if (Interlocked.CompareExchange(ref _subiendo, 1, 0) != 0) return;   // la anterior sigue en curso
        var e = Estado.Estado!;
        var cfg = Estado.Config;
        string estadoJson, cicloJson;
        try
        {
            // Lo que se publica en internet NO incluye IPs, tokens, sesiones ni la bitácora de seguridad
            var publico = new Dictionary<string, object?>
            {
                ["actualizado"] = e.Fecha.ToString("s", Inv),
                ["simulado"] = Estado.Simulado,
                ["cultivo"] = e.Datos["cultivo"],
                ["lecturas"] = e.Datos["lecturas"],
                ["semaforos"] = e.Datos["semaforos"],
                ["actuadores"] = e.Datos["actuadores"],
                ["horario"] = e.Datos["horario"],
                ["riego"] = e.Datos["riego"],
                ["alertas"] = e.Datos["alertas"],
                ["hilos"] = Estado.Hilos.Values.OrderBy(h => h.Nombre).Select(h => new { nombre = h.Nombre, descripcion = h.Descripcion, activo = h.Activo }),
                ["encendidoDesde"] = Estado.Inicio.ToString("s", Inv)
            };
            estadoJson = JsonSerializer.Serialize(publico, JsonOpc);
            cicloJson = JsonSerializer.Serialize(CicloDeVida(cfg), JsonOpc);
        }
        catch
        {
            Interlocked.Exchange(ref _subiendo, 0);
            throw;
        }

        var nube = _nube!;
        _tareaNube = Task.Run(async () =>
        {
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(Token);
            limite.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                string msg = $"Datos del rack {DateTime.Now:yyyy-MM-dd HH:mm}";
                await nube.SubirAsync("estado.json", estadoJson, msg, limite.Token);
                await nube.SubirAsync("ciclo_vida.json", cicloJson, msg, limite.Token);
                if (Interlocked.Exchange(ref _fallasNube, 0) > 0) Estado.Anotar("nube", "Conexión con GitHub recuperada");
                Estado.UltimaNube = $"ok {DateTime.Now:s}";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                int fallas = Interlocked.Increment(ref _fallasNube);
                Estado.UltimaNube = $"error {DateTime.Now:s}: {ex.Message}";
                if (fallas == 1) Estado.Anotar("nube", $"No se pudo subir a GitHub ({ex.Message}); se reintenta más tarde");
            }
            finally { Interlocked.Exchange(ref _subiendo, 0); }
        });
    }

    protected override void AlTerminar()
    {
        try { Guardar(); GuardarEventos(); EscribirDatosJson(); } catch (Exception ex) { Console.WriteLine($"  ! {ex.Message}"); }
        _tareaNube?.Wait(TimeSpan.FromSeconds(5));
        _nube?.Dispose();
        _bd?.Dispose();
    }
}
