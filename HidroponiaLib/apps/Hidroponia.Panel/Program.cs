// Panel en tiempo real del rack de hidroponía.
// Lee los sensores reales (DS18B20, DHT22, BH1750 y nivel de agua HW-038 + ADS1115), enciende
// los 3 semáforos, controla los relevadores, guarda en SQLite y escribe
// /var/www/html/api/datos.json para las páginas (10.42.0.1 y 10.42.0.1:5001).
//
// Los rangos (mínimo · ideal · máximo), la planta, la fecha de siembra y la calibración del
// nivel se leen de ~/hidroponia.db (las tablas que edita la página :5001), así los LEDs
// físicos y las dos páginas muestran SIEMPRE el mismo color.
//
//   dotnet run --project apps/Hidroponia.Panel                         (hardware real)
//   dotnet run --project apps/Hidroponia.Panel -- --simulado --web ./api   (sin Raspberry)

using System.Globalization;
using System.Text.Json;
using Hidroponia.Dominio;
using Hidroponia.Hardware;
using Hidroponia.Hardware.Buses;
using Hidroponia.Hardware.Indicadores;
using Hidroponia.Hardware.Placa;
using Hidroponia.Hardware.Relevadores;
using Hidroponia.Hardware.Sensores;
using Hidroponia.Hardware.Simulacion;
using Microsoft.Data.Sqlite;

var inv = CultureInfo.InvariantCulture;
string? Arg(string nombre)
{
    int i = Array.IndexOf(args, nombre);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

bool simulado = args.Contains("--simulado");
string carpetaWeb = Arg("--web") ?? "/var/www/html/api";
string rutaBd = Arg("--bd") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "hidroponia.db");
bool siembraFija = DateOnly.TryParse(Arg("--siembra"), inv, out var fs);
var siembra = siembraFija ? fs : new DateOnly(2026, 9, 19);
// Horario de luz y riego (se pueden cambiar al arrancar el panel)
//   --horas-luz 16      horas de luz al día (si no se da: 16 h, o más si la etapa pide más)
//   --inicio-luz 6      hora en que prenden las luces (6 = 6:00)
//   --bomba-dia 10      minutos encendida por cada 30 min mientras hay luz (10/30 = 33 %)
//   --bomba-noche 5     minutos encendida por cada 30 min de noche (5/30 = 17 %)
double? horasLuzFijas = double.TryParse(Arg("--horas-luz"), NumberStyles.Float, inv, out var hLuz) ? hLuz : null;
double inicioLuz = double.TryParse(Arg("--inicio-luz"), NumberStyles.Float, inv, out var iLuz) ? iLuz : 6;
int bombaDia = int.TryParse(Arg("--bomba-dia"), out var bDia) ? Math.Clamp(bDia, 0, 30) : 10;
int bombaNoche = int.TryParse(Arg("--bomba-noche"), out var bNoche) ? Math.Clamp(bNoche, 0, 30) : 5;
const int CicloRiegoMin = 30;
const int MsCiclo = 3000;
const int SegundosGuardar = 30;
const int SegundosReconectar = 30;
const int FallasParaAviso = 3;        // lecturas fallidas seguidas antes de parpadear en rojo
const int FallasParaReconectar = 5;   // lecturas fallidas seguidas antes de volver a iniciar el sensor
const double LuxNoche = 100;          // de noche, menos de esto = oscuro (correcto)
const string FormatoFecha = "yyyy-MM-dd HH:mm:ss";

bool salir = false;
Console.CancelKeyPress += (_, e) => { e.Cancel = true; salir = true; };

int numPlantas = 12;
var cultivo = new Cultivo("rack-1", CatalogoPlantas.LechugaRomana, siembra, numPlantas, "Rack NFT de 3 niveles");

// Claves del JSON y de la base de datos para cada magnitud
var claves = new Dictionary<Magnitud, string>
{
    [Magnitud.TemperaturaAgua] = "temperaturaAgua",
    [Magnitud.TemperaturaAire] = "temperaturaAire",
    [Magnitud.HumedadAire] = "humedad",
    [Magnitud.Luminosidad] = "luz"
};
var variableBd = new Dictionary<Magnitud, string>
{
    [Magnitud.TemperaturaAgua] = "temp_agua",
    [Magnitud.TemperaturaAire] = "temp_aire",
    [Magnitud.HumedadAire] = "humedad",
    [Magnitud.Luminosidad] = "luz"
};
var origen = new Dictionary<Magnitud, string>
{
    [Magnitud.TemperaturaAgua] = "DS18B20",
    [Magnitud.TemperaturaAire] = "DHT22",
    [Magnitud.HumedadAire] = "DHT22",
    [Magnitud.Luminosidad] = "BH1750"
};

// ---------------------------------------------------------------- Hardware
PlacaRaspberry? placa = null;
IndicadorSemaforo ledAgua, ledLuz, ledAire;
IRelevador bomba, lamparas;
var sondas = new List<Ds18b20>();
Dht22? dht = null;
Bh1750? bh = null;
SensorNivelAgua? nivel = null;
IBusOneWire oneWire;
IFuenteIio? iio = null;
Func<Bh1750> crearBh;
Func<SensorNivelAgua> crearNivel;

if (simulado)
{
    var t0 = DateTime.Now;
    double Onda(double c, double a, double p) => c + a * Math.Sin((DateTime.Now - t0).TotalSeconds * 2 * Math.PI / p);
    oneWire = new OneWireSimulado().Agregar("28-00000a1b2c3d", () => Onda(21.5, 5, 120));
    iio = IioSimulado.Dht22(() => Onda(21, 2, 300), () => Onda(60, 9, 240));
    crearBh = () => new Bh1750(I2cSimulado.Bh1750(() => Math.Max(0, Onda(16000, 9000, 200))), esperar: _ => { });
    crearNivel = () => new SensorNivelAgua(() => Math.Max(0, Onda(1.0, 0.7, 180)));
    ledAgua = new IndicadorSemaforo(new SalidaSimulada(), new SalidaSimulada(), new SalidaSimulada());
    ledLuz = new IndicadorSemaforo(new SalidaSimulada(), new SalidaSimulada(), new SalidaSimulada());
    ledAire = new IndicadorSemaforo(new SalidaSimulada(), new SalidaSimulada(), new SalidaSimulada());
    bomba = new RelevadorGpio("Bomba", new SalidaSimulada());
    lamparas = new RelevadorGpio("Lámparas", new SalidaSimulada());
}
else
{
    placa = new PlacaRaspberry();
    oneWire = placa.OneWire();
    iio = placa.Iio();
    // Los dispositivos I2C se abren UNA vez y se reutilizan en cada reintento
    // (BH1750 en 0x23 y ADS1115 en 0x48 comparten SDA pin 3 / SCL pin 5).
    var p = placa;
    IDispositivoI2c? devBh = null, devAds = null;
    var alimNivel = p.Salida(PinesHidroponia.NivelVcc);       // GPIO24 (pin 18), empieza apagado
    crearBh = () => new Bh1750(new DispositivoCompartido(devBh ??= p.I2c(Bh1750.DireccionAddrBajo)));
    crearNivel = () => new SensorNivelAgua(devAds ??= p.I2c(SensorNivelAgua.Direccion), alimNivel);
    ledAgua = placa.Semaforo(PinesHidroponia.LedVerde, PinesHidroponia.LedAmarillo, PinesHidroponia.LedRojo);
    ledLuz = placa.Semaforo(PinesHidroponia.LuzVerde, PinesHidroponia.LuzAmarillo, PinesHidroponia.LuzRojo);
    ledAire = placa.Semaforo(PinesHidroponia.AireVerde, PinesHidroponia.AireAmarillo, PinesHidroponia.AireRojo);
    bomba = placa.Relevador("Bomba", PinesHidroponia.RelevadorBomba);
    lamparas = placa.Relevador("Lámparas", PinesHidroponia.RelevadorLamparas);
}
var semAgua = new ControlSemaforo(ledAgua);
var semLuz = new ControlSemaforo(ledLuz);
var semAire = new ControlSemaforo(ledAire);
var proteccion = new ProteccionBomba();

// Conecta los sensores que falten (se llama al inicio y cada 30 s)
void Conectar()
{
    if (sondas.Count == 0)
    {
        sondas.AddRange(Ds18b20.Detectar(oneWire));
        if (sondas.Count > 0) Console.WriteLine($"✔ DS18B20 conectado: {sondas[0].Id}");
    }
    if (dht is null && iio is { Disponible: true })
    {
        dht = new Dht22(iio);
        Console.WriteLine("✔ DHT22 conectado");
    }
    if (bh is null)
    {
        try
        {
            var nuevo = crearBh();
            nuevo.LeerLux();            // comprueba que responde
            bh = nuevo;
            Console.WriteLine("✔ BH1750 conectado (0x23)");
        }
        catch (SensorException ex) { Console.WriteLine($"  ! BH1750 (0x23) no responde: {ex.Message}"); }
    }
    if (nivel is null)
    {
        try
        {
            var nuevo = crearNivel();
            nuevo.LeerVoltaje();
            nivel = nuevo;
            Console.WriteLine("✔ Sensor de nivel HW-038 + ADS1115 conectado (0x48)");
        }
        catch (SensorException) { /* todavía no está conectado: la bomba trabaja sin protección */ }
    }
}

// ---------------------------------------------------------------- SQLite
Directory.CreateDirectory(carpetaWeb);
using var bd = new SqliteConnection($"Data Source={rutaBd};Default Timeout=10");
bd.Open();
Ejecutar(@"
    PRAGMA journal_mode = WAL;
    CREATE TABLE IF NOT EXISTS registros (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        fecha TEXT NOT NULL,
        temp_agua REAL, temp_aire REAL, humedad REAL, luz REAL,
        etapa TEXT, estado_general TEXT, led TEXT,
        bomba INTEGER, lamparas INTEGER);
    CREATE INDEX IF NOT EXISTS idx_registros_fecha ON registros (fecha);
    CREATE TABLE IF NOT EXISTS config (clave TEXT PRIMARY KEY, valor TEXT);");
if (!Columnas("registros").Contains("nivel_agua")) Ejecutar("ALTER TABLE registros ADD COLUMN nivel_agua REAL");

void Ejecutar(string sql)
{
    using var c = bd.CreateCommand();
    c.CommandText = sql;
    c.ExecuteNonQuery();
}

HashSet<string> Columnas(string tabla)
{
    var res = new HashSet<string>();
    using var c = bd.CreateCommand();
    c.CommandText = $"PRAGMA table_info({tabla})";
    using var r = c.ExecuteReader();
    while (r.Read()) res.Add(r.GetString(1));
    return res;
}

bool TablaExiste(string nombre)
{
    using var c = bd.CreateCommand();
    c.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$n";
    c.Parameters.AddWithValue("$n", nombre);
    return c.ExecuteScalar() is not null;
}

// ----------------------------------------- Rangos y calibración desde la página :5001
var rangosWeb = new Dictionary<string, RangoWeb>();
string? plantaWeb = null;
double nivelSeco = 0.05, nivelLleno = 1.50;          // volts; se calibran desde la página
bool nivelCalibrado = false;                         // true cuando ya se calibró SECO y LLENO
var rangoNivelPorDefecto = new RangoWeb(20, 40, 100, 100);

void CargarConfigWeb()
{
    try
    {
        var nuevos = new Dictionary<string, RangoWeb>();
        if (TablaExiste("parametros") && TablaExiste("cultivo_actual") && TablaExiste("plantas"))
        {
            using (var c = bd.CreateCommand())
            {
                c.CommandText = @"SELECT pa.variable, pa.minimo, pa.ideal_min, pa.ideal_max, pa.maximo
                                  FROM parametros pa JOIN cultivo_actual ca ON ca.planta_id = pa.planta_id
                                  WHERE ca.id = 1";
                using var r = c.ExecuteReader();
                while (r.Read())
                    if (!r.IsDBNull(1) && !r.IsDBNull(2) && !r.IsDBNull(3) && !r.IsDBNull(4))
                        nuevos[r.GetString(0)] = new RangoWeb(r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4));
            }
            using (var c = bd.CreateCommand())
            {
                c.CommandText = @"SELECT pl.nombre, ca.fecha_siembra, ca.num_plantas
                                  FROM cultivo_actual ca JOIN plantas pl ON pl.id = ca.planta_id WHERE ca.id = 1";
                using var r = c.ExecuteReader();
                if (r.Read())
                {
                    plantaWeb = r.GetString(0);
                    int n = r.IsDBNull(2) ? 12 : r.GetInt32(2);
                    var f = !siembraFija && DateOnly.TryParse(r.GetString(1), inv, out var fw) ? fw : cultivo.FechaSiembra;
                    if (f != cultivo.FechaSiembra || n != cultivo.NumeroPlantas)
                        cultivo = new Cultivo("rack-1", CatalogoPlantas.LechugaRomana, f, n, "Rack NFT de 3 niveles");
                }
            }
        }
        rangosWeb = nuevos;
        using (var c = bd.CreateCommand())
        {
            c.CommandText = "SELECT clave, valor FROM config WHERE clave IN ('nivel_seco_v', 'nivel_lleno_v')";
            using var r = c.ExecuteReader();
            int calibrados = 0;
            while (r.Read())
            {
                if (!double.TryParse(r.GetString(1), NumberStyles.Float, inv, out var v)) continue;
                if (r.GetString(0) == "nivel_seco_v") nivelSeco = v; else nivelLleno = v;
                calibrados++;
            }
            nivelCalibrado = calibrados == 2 && nivelLleno - nivelSeco >= 0.05;
        }
    }
    catch (SqliteException ex) { Console.WriteLine($"  ! No se pudieron leer los rangos de la página: {ex.Message}"); }
}

// Umbral de una magnitud: el de la página (tabla parametros) o, si no hay, el del catálogo
Umbral? UmbralDe(Magnitud m, EtapaCrecimiento etapa)
{
    if (rangosWeb.TryGetValue(variableBd[m], out var r))
    {
        try { return Umbral.Crear(m, r.IdealMin, r.IdealMax, r.Min, r.Max); }
        catch (ArgumentException) { }
    }
    return etapa.Umbrales.TryGetValue(m, out var u) ? u : null;
}

static EstadoVariable Clasificar(double v, RangoWeb r) =>
    v >= r.IdealMin && v <= r.IdealMax ? EstadoVariable.Ideal
    : v >= r.Min && v <= r.Max ? EstadoVariable.Precaucion
    : EstadoVariable.Critico;

object Valor(double? v) => v.HasValue ? Math.Round(v.Value, 2) : DBNull.Value;

void Guardar(DateTime fecha, Dictionary<Magnitud, double> ult, double? nivelPct, EvaluacionCultivo ev, string? led)
{
    using var c = bd.CreateCommand();
    c.CommandText = @"INSERT INTO registros (fecha, temp_agua, temp_aire, humedad, luz, nivel_agua, etapa, estado_general, led, bomba, lamparas)
                      VALUES ($f, $ta, $tai, $h, $l, $n, $e, $g, $led, $b, $lm)";
    double? Get(Magnitud m) => ult.TryGetValue(m, out var v) ? v : null;
    c.Parameters.AddWithValue("$f", fecha.ToString(FormatoFecha, inv));
    c.Parameters.AddWithValue("$ta", Valor(Get(Magnitud.TemperaturaAgua)));
    c.Parameters.AddWithValue("$tai", Valor(Get(Magnitud.TemperaturaAire)));
    c.Parameters.AddWithValue("$h", Valor(Get(Magnitud.HumedadAire)));
    c.Parameters.AddWithValue("$l", Valor(Get(Magnitud.Luminosidad)));
    c.Parameters.AddWithValue("$n", Valor(nivelPct));
    c.Parameters.AddWithValue("$e", ev.Etapa.Nombre);
    c.Parameters.AddWithValue("$g", ev.Resultados.Count == 0 ? DBNull.Value : ev.EstadoGeneral.Color());
    c.Parameters.AddWithValue("$led", (object?)led ?? DBNull.Value);
    c.Parameters.AddWithValue("$b", bomba.Encendido ? 1 : 0);
    c.Parameters.AddWithValue("$lm", lamparas.Encendido ? 1 : 0);
    c.ExecuteNonQuery();
}

// Últimas 24 h en promedios de 5 minutos, para la gráfica
List<object> Historial()
{
    var lista = new List<object>();
    using var c = bd.CreateCommand();
    c.CommandText = @"
        SELECT MIN(fecha), AVG(temp_agua), AVG(temp_aire), AVG(humedad), AVG(luz), AVG(nivel_agua)
        FROM registros WHERE fecha >= $desde
        GROUP BY strftime('%Y-%m-%d %H', fecha), CAST(strftime('%M', fecha) AS INTEGER) / 5
        ORDER BY 1";
    c.Parameters.AddWithValue("$desde", DateTime.Now.AddDays(-1).ToString(FormatoFecha, inv));
    using var r = c.ExecuteReader();
    double? Leer(int i, int dec) => r.IsDBNull(i) ? null : Math.Round(r.GetDouble(i), dec);
    while (r.Read())
    {
        var t = DateTime.ParseExact(r.GetString(0), FormatoFecha, inv);
        lista.Add(new
        {
            t = t.ToString("s", inv),
            temperaturaAgua = Leer(1, 1),
            temperaturaAire = Leer(2, 1),
            humedad = Leer(3, 1),
            luz = Leer(4, 0),
            nivelAgua = Leer(5, 0)
        });
    }
    return lista;
}

// ---------------------------------------------------------------- Ciclo principal
Console.WriteLine($"Panel de hidroponía · {cultivo}");
Console.WriteLine($"Páginas: http://10.42.0.1  y  http://10.42.0.1:5001   ·   JSON: {Path.Combine(carpetaWeb, "datos.json")}   ·   BD: {rutaBd}");
Console.WriteLine(simulado ? "MODO SIMULADO (sin hardware)\n" : "Ctrl+C para detener.\n");
CargarConfigWeb();
Conectar();
ledAgua.Probar();
ledLuz.Probar();
ledAire.Probar();

var ultimoGuardado = DateTime.MinValue;
var ultimaConexion = DateTime.Now;
var ultimoMensaje = DateTime.MinValue;
List<object> historial = Historial();
int fallasAgua = 0, fallasAire = 0, fallasLuz = 0, fallasNivel = 0;

while (!salir)
{
    var ahora = DateTime.Now;
    var hoy = DateOnly.FromDateTime(ahora);
    if ((ahora - ultimaConexion).TotalSeconds >= SegundosReconectar)
    {
        CargarConfigWeb();
        Conectar();
        ultimaConexion = ahora;
    }

    var etapa = cultivo.EtapaActual(hoy);
    int dia = cultivo.DiasDesdeSiembra(hoy);
    double hora = ahora.TimeOfDay.TotalHours;
    double horasLuz = Math.Min(horasLuzFijas ?? Math.Max(etapa.HorasLuz, 16), 24);
    double finLuz = inicioLuz + horasLuz;
    bool periodoDeLuz = (hora >= inicioLuz && hora < finLuz) || (finLuz > 24 && hora < finLuz - 24);

    // 1) Leer sensores
    var mediciones = new List<Medicion>();
    var errores = new Dictionary<Magnitud, string>();
    void LeerSensor(ISensor? s, params Magnitud[] mags)
    {
        if (s is null) { foreach (var m in mags) errores[m] = "Sensor no detectado"; return; }
        if (s.IntentarLeer(out var ms, out var err)) mediciones.AddRange(ms);
        else foreach (var m in mags) errores[m] = err ?? "Error de lectura";
    }
    LeerSensor(sondas.FirstOrDefault(), Magnitud.TemperaturaAgua);
    LeerSensor(dht, Magnitud.TemperaturaAire, Magnitud.HumedadAire);
    LeerSensor(bh, Magnitud.Luminosidad);
    var ult = mediciones.GroupBy(m => m.Magnitud).ToDictionary(g => g.Key, g => g.Last().Valor);

    // Fallas seguidas de un sensor que SÍ está conectado (si no está conectado se trata aparte)
    fallasAgua = sondas.Count > 0 && errores.ContainsKey(Magnitud.TemperaturaAgua) ? fallasAgua + 1 : 0;
    fallasAire = dht is not null && errores.ContainsKey(Magnitud.TemperaturaAire) ? fallasAire + 1 : 0;
    fallasLuz = bh is not null && errores.ContainsKey(Magnitud.Luminosidad) ? fallasLuz + 1 : 0;
    if (bh is not null && fallasLuz >= FallasParaReconectar)
    {
        Console.WriteLine("  ! El BH1750 dejó de responder: se vuelve a iniciar");
        bh = null;                       // Conectar() lo crea de nuevo (mismo dispositivo I2C)
        fallasLuz = 0;
        ultimaConexion = DateTime.MinValue;
    }

    // Nivel de agua (HW-038 + ADS1115)
    double? voltsNivel = null, pctNivel = null;
    string? errorNivel = null;
    if (nivel is null) errorNivel = "Sensor no detectado (ADS1115 en 0x48)";
    else
    {
        try
        {
            voltsNivel = nivel.LeerVoltaje();
            pctNivel = SensorNivelAgua.Porcentaje(voltsNivel.Value, nivelSeco, nivelLleno);
            fallasNivel = 0;
        }
        catch (SensorException ex)
        {
            errorNivel = ex.Message;
            if (++fallasNivel >= FallasParaReconectar) { nivel = null; fallasNivel = 0; }
        }
    }
    var rNivel = rangosWeb.GetValueOrDefault("nivel_agua", rangoNivelPorDefecto);
    EstadoVariable? estNivel = pctNivel is { } pn ? Clasificar(pn, rNivel) : null;

    // 2) Evaluar con los rangos de la página (o del catálogo si no hay)
    var resultados = new List<ResultadoVariable>();
    foreach (var m in mediciones)
    {
        if (m.Magnitud == Magnitud.Luminosidad && !periodoDeLuz) continue;   // de noche se evalúa aparte
        var u = UmbralDe(m.Magnitud, etapa);
        if (u is not null) resultados.Add(new ResultadoVariable(m, u, u.Clasificar(m.Valor)));
    }
    var ev = new EvaluacionCultivo(cultivo, etapa, dia, cultivo.Maduracion(hoy), resultados);

    // 3) Actuadores: lámparas por horario; bomba X min de cada 30, solo si hay agua suficiente
    lamparas.Establecer(periodoDeLuz);
    int minBomba = periodoDeLuz ? bombaDia : bombaNoche;
    bool tocaRiego = ahora.Minute % CicloRiegoMin < minBomba;
    bool estabaBloqueada = proteccion.Bloqueada;
    proteccion.Actualizar(nivelCalibrado ? pctNivel : null, rNivel.Min, rNivel.IdealMin);   // sin calibrar no bloquea la bomba
    if (proteccion.Bloqueada != estabaBloqueada)
        Console.WriteLine(proteccion.Bloqueada ? $"  ! Nivel de agua bajo ({pctNivel} %): bomba BLOQUEADA"
                                               : $"  ✔ Nivel recuperado ({pctNivel} %): bomba desbloqueada");
    bomba.Establecer(tocaRiego && !proteccion.Bloqueada);

    // 4) Semáforos físicos (y los de las páginas, que usan los mismos colores)
    //    · AGUA  = el peor entre temperatura del agua y nivel de agua
    //    · LUZ   = de día contra el rango de la planta; de noche verde si está oscuro, amarillo si hay luz
    //    · AIRE  = el peor entre temperatura y humedad del aire
    //    Sensor sin lectura 3 veces seguidas → el rojo PARPADEA. 1–2 fallas → se queda el color anterior.
    var tAire = ev.EstadoDe(Magnitud.TemperaturaAire);
    var hAire = ev.EstadoDe(Magnitud.HumedadAire);
    EstadoVariable? estAire = tAire is null ? hAire : hAire is null ? tAire : tAire.Value.Peor(hAire.Value);
    var estTempAgua = ev.EstadoDe(Magnitud.TemperaturaAgua);
    // El semáforo del AGUA se basa en la temperatura del agua (DS18B20). El nivel solo se suma
    // cuando ya se calibró SECO y LLENO en la página :5001; sin calibrar, su % no es confiable
    // y pondría el semáforo en rojo aunque la temperatura esté bien.
    EstadoVariable? nivelParaLed = nivelCalibrado ? estNivel : null;
    EstadoVariable? estAgua = estTempAgua is null ? nivelParaLed : nivelParaLed is null ? estTempAgua : estTempAgua.Value.Peor(nivelParaLed.Value);

    EstadoVariable? estLuz = null;
    string? notaLuz = null;
    if (ult.TryGetValue(Magnitud.Luminosidad, out var lux))
    {
        if (periodoDeLuz) estLuz = ev.EstadoDe(Magnitud.Luminosidad);
        else if (lux <= LuxNoche) { estLuz = EstadoVariable.Ideal; notaLuz = "Noche: está oscuro, la planta descansa"; }
        else { estLuz = EstadoVariable.Precaucion; notaLuz = $"Noche: hay {lux:0} lx, la planta debería estar a oscuras"; }
    }

    semAgua.Decidir(estAgua, sondas.Count == 0 && pctNivel is null, fallasAgua);
    semLuz.Decidir(estLuz, bh is null, fallasLuz);
    semAire.Decidir(estAire, dht is null, fallasAire);
    string? led = semAgua.Color;

    // 5) Guardar en SQLite cada 30 s
    if ((ahora - ultimoGuardado).TotalSeconds >= SegundosGuardar)
    {
        try
        {
            Guardar(ahora, ult, pctNivel, ev, led);
            historial = Historial();
        }
        catch (SqliteException ex) { Console.WriteLine($"  ! No se pudo guardar en la base: {ex.Message}"); }
        ultimoGuardado = ahora;
    }

    // 6) Escribir datos.json
    var lecturas = new Dictionary<string, object?>();
    foreach (var (mag, clave) in claves)
    {
        var umbral = UmbralDe(mag, etapa);
        var res = ev.Resultados.FirstOrDefault(r => r.Medicion.Magnitud == mag);
        bool esLuz = mag == Magnitud.Luminosidad;
        lecturas[clave] = new
        {
            nombre = mag.Nombre(),
            unidad = mag.Unidad(),
            sensor = origen[mag],
            valor = ult.TryGetValue(mag, out var v) ? Math.Round(v, esLuz ? 0 : 1) : (double?)null,
            estado = esLuz ? estLuz?.Color() : res?.Estado.Color(),
            mensaje = esLuz && notaLuz is not null ? notaLuz : res?.Mensaje,
            error = errores.TryGetValue(mag, out var err) ? err : null,
            ideal = umbral is null ? null : new[] { umbral.Ideal.Min, umbral.Ideal.Max },
            tolerable = umbral is null ? null : new[] { umbral.Tolerable.Min, umbral.Tolerable.Max }
        };
    }
    string? MensajeNivel()
    {
        if (pctNivel is not { } p) return null;
        if (!nivelCalibrado) return "Sin calibrar: calibra SECO y LLENO en la página :5001";
        if (proteccion.Bloqueada) return $"Nivel bajo: bomba detenida hasta llegar a {rNivel.IdealMin:0} %";
        return estNivel switch
        {
            EstadoVariable.Ideal => $"Nivel correcto (ideal {rNivel.IdealMin:0}–{rNivel.IdealMax:0} %)",
            EstadoVariable.Precaucion => $"Nivel bajando: rellena pronto (mínimo {rNivel.Min:0} %)",
            _ => $"Nivel crítico ({p:0} %): rellena el depósito"
        };
    }
    lecturas["nivelAgua"] = new
    {
        nombre = "Nivel de agua",
        unidad = "%",
        sensor = "HW-038 + ADS1115",
        valor = pctNivel,
        voltaje = voltsNivel,
        estado = nivelCalibrado ? estNivel?.Color() : null,
        mensaje = MensajeNivel(),
        error = errorNivel,
        ideal = new[] { rNivel.IdealMin, rNivel.IdealMax },
        tolerable = new[] { rNivel.Min, rNivel.Max },
        calibracion = new { seco = nivelSeco, lleno = nivelLleno, calibrado = nivelCalibrado }
    };

    var alertas = ev.Resultados.Where(r => r.Estado != EstadoVariable.Ideal)
        .Select(r => new
        {
            nivel = r.Estado == EstadoVariable.Critico ? "critico" : "aviso",
            titulo = $"{r.Medicion.Magnitud.Nombre()}: {r.Medicion.Valor:0.#} {r.Medicion.Unidad}",
            texto = r.Mensaje
        }).ToList();
    if (!periodoDeLuz && estLuz == EstadoVariable.Precaucion)
        alertas.Add(new { nivel = "aviso", titulo = $"Luminosidad: {lux:0} lx", texto = notaLuz! });
    if (nivelCalibrado && estNivel is { } en && en != EstadoVariable.Ideal)
        alertas.Add(new { nivel = en == EstadoVariable.Critico || proteccion.Bloqueada ? "critico" : "aviso",
                          titulo = $"Nivel de agua: {pctNivel:0} %", texto = MensajeNivel()! });

    var datos = new
    {
        actualizado = ahora.ToString("s", inv),
        simulado,
        cultivo = new
        {
            planta = plantaWeb ?? cultivo.Planta.Nombre,
            plantas = cultivo.NumeroPlantas,
            siembra = cultivo.FechaSiembra.ToString("yyyy-MM-dd", inv),
            dia,
            etapa = etapa.Nombre,
            horasLuz,
            maduracion = ev.Maduracion.ToString(),
            porcentaje = cultivo.PorcentajeMaduracion(hoy),
            cosechaDesde = cultivo.CosechaDesde.ToString("yyyy-MM-dd", inv),
            cosechaHasta = cultivo.CosechaHasta.ToString("yyyy-MM-dd", inv)
        },
        lecturas,
        estadoGeneral = ev.Resultados.Count == 0 ? null : ev.EstadoGeneral.Color(),
        led,
        actuadores = new
        {
            bomba = bomba.Encendido, lamparas = lamparas.Encendido, periodoDeLuz,
            riegoProgramado = tocaRiego, bombaBloqueada = proteccion.Bloqueada
        },
        semaforos = new { agua = semAgua.Color, luz = semLuz.Color, aire = semAire.Color },
        horario = new
        {
            inicioLuz = TimeSpan.FromHours(inicioLuz % 24).ToString(@"hh\:mm"),
            finLuz = TimeSpan.FromHours(finLuz % 24).ToString(@"hh\:mm"),
            horasLuz
        },
        riego = new
        {
            cicloMin = CicloRiegoMin,
            minutosAhora = minBomba,
            porcentajeAhora = Math.Round(minBomba * 100.0 / CicloRiegoMin),
            minutosDia = bombaDia, porcentajeDia = Math.Round(bombaDia * 100.0 / CicloRiegoMin),
            minutosNoche = bombaNoche, porcentajeNoche = Math.Round(bombaNoche * 100.0 / CicloRiegoMin)
        },
        alertas,
        historial
    };
    try
    {
        var archivo = Path.Combine(carpetaWeb, "datos.json");
        var tmp = archivo + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(datos));
        File.Move(tmp, archivo, true);
    }
    catch (IOException ex) { Console.WriteLine($"  ! No se pudo escribir datos.json: {ex.Message}"); }

    // 7) Mensaje en la terminal cada ~6 s
    if ((ahora - ultimoMensaje).TotalSeconds >= 6)
    {
        string Txt(Magnitud m, string f) => ult.TryGetValue(m, out var x) ? x.ToString(f, inv) : "--";
        Console.WriteLine($"[{ahora:HH:mm:ss}] Agua {Txt(Magnitud.TemperaturaAgua, "0.0")} °C | Nivel {(pctNivel is { } pp ? $"{pp:0} % ({voltsNivel:0.00} V)" : "--")} | " +
                          $"Aire {Txt(Magnitud.TemperaturaAire, "0.0")} °C | Hum {Txt(Magnitud.HumedadAire, "0")} % | Luz {Txt(Magnitud.Luminosidad, "0")} lx | " +
                          $"Semáforos agua={semAgua.Color ?? "apagado"} luz={semLuz.Color ?? "apagado"} aire={semAire.Color ?? "apagado"} | " +
                          $"bomba {(bomba.Encendido ? "ON" : "OFF")}{(proteccion.Bloqueada ? " (BLOQUEADA)" : "")} | lámparas {(lamparas.Encendido ? "ON" : "OFF")}");
        foreach (var (m, msg) in errores) Console.WriteLine($"    ! {m.Nombre()}: {msg}");
        ultimoMensaje = ahora;
    }

    // Espera del ciclo; mientras tanto, parpadea el rojo de los sensores sin lectura
    for (int i = 0; i < MsCiclo / 100 && !salir; i++)
    {
        if (i % 5 == 0) { semAgua.Parpadear(); semLuz.Parpadear(); semAire.Parpadear(); }
        Thread.Sleep(100);
    }
}

ledAgua.Apagar();
ledLuz.Apagar();
ledAire.Apagar();
bomba.Apagar();
lamparas.Apagar();
nivel?.Dispose();
placa?.Dispose();
Console.WriteLine("\nPanel detenido. LEDs y relevadores apagados.");

// ---------------------------------------------------------------- Tipos auxiliares

/// <summary>Rango de la tabla parametros: mínimo · ideal desde · ideal hasta · máximo.</summary>
record RangoWeb(double Min, double IdealMin, double IdealMax, double Max);

/// <summary>Decide qué muestra un semáforo físico y recuerda el color para las páginas.</summary>
sealed class ControlSemaforo
{
    private readonly IndicadorSemaforo _leds;
    private bool _encendido;

    public ControlSemaforo(IndicadorSemaforo leds) => _leds = leds;

    /// <summary>"verde", "amarillo", "rojo", "falla" (rojo parpadeando) o null (apagado).</summary>
    public string? Color { get; private set; }

    public void Decidir(EstadoVariable? estado, bool sinSensor, int fallasSeguidas)
    {
        if (sinSensor || fallasSeguidas >= 3) { Color = "falla"; return; }   // parpadea en Parpadear()
        if (fallasSeguidas > 0) return;                                      // falla aislada: se queda igual
        if (estado is { } e) { _leds.Mostrar(e); Color = e.Color(); }
        else { _leds.Apagar(); Color = null; }
    }

    public void Parpadear()
    {
        if (Color != "falla") return;
        _encendido = !_encendido;
        if (_encendido) _leds.Mostrar(EstadoVariable.Critico); else _leds.Apagar();
    }
}

/// <summary>Envuelve el dispositivo I2C del BH1750 para que, al reiniciar el sensor,
/// no se cierre el bus (el mismo dispositivo se reutiliza en cada reintento).</summary>
sealed class DispositivoCompartido : IDispositivoI2c
{
    private readonly IDispositivoI2c _real;
    public DispositivoCompartido(IDispositivoI2c real) => _real = real;
    public int Bus => _real.Bus;
    public int Direccion => _real.Direccion;
    public void Escribir(ReadOnlySpan<byte> datos) => _real.Escribir(datos);
    public void Leer(Span<byte> destino) => _real.Leer(destino);
    public void Dispose() { /* lo libera la PlacaRaspberry al final */ }
}
