using System.Globalization;
using Hidroponia.Dominio;
using Hidroponia.Hardware.Indicadores;
using Hidroponia.Hardware.Relevadores;

namespace Hidroponia.CentroControl;

/// <summary>HILO 2 · Motor de reglas y umbrales.
/// Recibe cada lectura por el canal, la compara con los rangos de la planta (tabla parametros
/// o catálogo), decide la bomba y las lámparas y enciende los semáforos. Es el ÚNICO hilo que
/// escribe en los GPIO de salida. Despierta como máximo cada 0.5 s aunque no llegue lectura
/// nueva, para atender los comandos manuales y hacer parpadear el rojo de los sensores en falla.</summary>
public sealed class HiloReglas : HiloBase
{
    private const int CicloRiegoMin = 30;
    private const double LuxNoche = 100;
    private const int SegundosLecturaVieja = 30;        // sin lecturas nuevas: los sensores se consideran en falla
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan DuracionManual = TimeSpan.FromMinutes(15);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly (Magnitud Mag, string Clave, string Bd, string Sensor)[] Variables =
    {
        (Magnitud.TemperaturaAgua, "temperaturaAgua", "temp_agua", "DS18B20"),
        (Magnitud.TemperaturaAire, "temperaturaAire", "temp_aire", "DHT22"),
        (Magnitud.HumedadAire, "humedad", "humedad", "DHT22"),
        (Magnitud.Luminosidad, "luz", "luz", "BH1750")
    };

    private readonly SalidasRack _hw;
    private readonly ControlSemaforo _semAgua, _semLuz, _semAire;
    private readonly ProteccionBomba _proteccion = new();
    private LecturaSensores? _lectura;
    private ModoActuador _modoBomba = ModoActuador.Automatico, _modoLamparas = ModoActuador.Automatico;
    private DateTime? _manualHasta;
    private int _parpadeo;

    public HiloReglas(EstadoCompartido estado, SalidasRack hw)
        : base(estado, "2-reglas", "Compara con los umbrales y acciona relevadores y semáforos", 10)
    {
        _hw = hw;
        _semAgua = new ControlSemaforo(hw.LedAgua);
        _semLuz = new ControlSemaforo(hw.LedLuz);
        _semAire = new ControlSemaforo(hw.LedAire);
    }

    protected override void AlIniciar()
    {
        _hw.ApagarTodo();
        _hw.LedAgua.Probar();
        _hw.LedLuz.Probar();
        _hw.LedAire.Probar();
    }

    protected override void Vuelta()
    {
        // Espera una lectura nueva como máximo 0.5 s (WaitToReadAsync no ocupa CPU mientras espera)
        var lector = Estado.CanalLecturas.Reader;
        bool hayNueva = false;
        try { lector.WaitToReadAsync(Token).AsTask().Wait(Tick, Token); }
        catch (OperationCanceledException) { return; }
        catch (AggregateException) { /* el canal se cerró al apagar */ }
        while (lector.TryRead(out var l)) { _lectura = l; hayNueva = true; }   // solo importa la más reciente

        AtenderComandos();
        if (_manualHasta is { } h && DateTime.Now >= h) VolverAAutomatico("se cumplieron 15 min en manual");

        if (hayNueva || Estado.Estado is null || ++_parpadeo % 2 == 0) Evaluar();   // re-evalúa cada 1 s
        _semAgua.Parpadear(); _semLuz.Parpadear(); _semAire.Parpadear();
    }

    private void AtenderComandos()
    {
        while (Estado.Comandos.TryDequeue(out var c))
        {
            if (c.Actuador == "bomba") _modoBomba = c.Modo;
            else if (c.Actuador == "lamparas") _modoLamparas = c.Modo;
            else if (c.Actuador == "todo") _modoBomba = _modoLamparas = c.Modo;
            else continue;
            _manualHasta = _modoBomba == ModoActuador.Automatico && _modoLamparas == ModoActuador.Automatico
                ? null : DateTime.Now + DuracionManual;
            Estado.Anotar("control", $"{c.Usuario} ({c.Ip}) puso {c.Actuador} en {Texto(c.Modo)}");
        }
    }

    private void VolverAAutomatico(string motivo)
    {
        _modoBomba = _modoLamparas = ModoActuador.Automatico;
        _manualHasta = null;
        Estado.Anotar("control", $"Bomba y lámparas regresan a automático: {motivo}");
    }

    private static string Texto(ModoActuador m) => m switch
    {
        ModoActuador.Encendido => "ENCENDIDO manual",
        ModoActuador.Apagado => "APAGADO manual",
        _ => "automático"
    };

    private void Evaluar()
    {
        var cfg = Estado.Config;                 // una versión completa de la configuración
        var ahora = DateTime.Now;
        var hoy = DateOnly.FromDateTime(ahora);
        var cultivo = cfg.Cultivo;
        var etapa = cultivo.EtapaActual(hoy);
        int dia = cultivo.DiasDesdeSiembra(hoy);
        double hora = ahora.TimeOfDay.TotalHours;
        double horasLuz = Math.Min(cfg.HorasLuzFijas ?? Math.Max(etapa.HorasLuz, 16), 24);
        double finLuz = cfg.InicioLuz + horasLuz;
        bool periodoDeLuz = (hora >= cfg.InicioLuz && hora < finLuz) || (finLuz > 24 && hora < finLuz - 24);

        // Lectura vigente (si el hilo de sensores se atrasó más de 30 s, se trata como falla)
        var lec = _lectura;
        bool vieja = lec is null || (ahora - lec.Fecha).TotalSeconds > SegundosLecturaVieja;
        var ult = vieja ? new Dictionary<Magnitud, double>() : new Dictionary<Magnitud, double>(lec!.Valores);
        var errores = vieja
            ? Variables.ToDictionary(v => v.Mag, _ => "Sin lecturas recientes del hilo de sensores")
            : new Dictionary<Magnitud, string>(lec!.Errores);

        double? volts = vieja ? null : lec!.NivelVolts;
        double? pctNivel = volts is { } v ? SensorNivelAgua.Porcentaje(v, cfg.NivelSeco, cfg.NivelLleno) : null;
        var rNivel = cfg.Rangos.GetValueOrDefault("nivel_agua", new RangoWeb(20, 40, 100, 100));
        EstadoVariable? estNivel = pctNivel is { } pn ? Clasificar(pn, rNivel) : null;

        // ---------- Evaluación con los umbrales
        var resultados = new List<ResultadoVariable>();
        foreach (var (mag, valor) in ult)
        {
            if (mag == Magnitud.Luminosidad && !periodoDeLuz) continue;
            var u = UmbralDe(cfg, mag, etapa);
            if (u is not null) resultados.Add(new ResultadoVariable(new Medicion(mag, valor, ahora, Variables.First(x => x.Mag == mag).Sensor), u, u.Clasificar(valor)));
        }
        var ev = new EvaluacionCultivo(cultivo, etapa, dia, cultivo.Maduracion(hoy), resultados);

        // ---------- Actuadores (automático, salvo orden manual vigente)
        int minBomba = periodoDeLuz ? cfg.BombaDia : cfg.BombaNoche;
        bool tocaRiego = ahora.Minute % CicloRiegoMin < minBomba;
        bool estabaBloqueada = _proteccion.Bloqueada;
        // Sin calibrar el nivel no bloquea; con lecturas viejas y nivel calibrado no se arriesga la bomba
        _proteccion.Actualizar(cfg.NivelCalibrado ? pctNivel : null, rNivel.Min, rNivel.IdealMin);
        bool nivelDesconocido = cfg.NivelCalibrado && pctNivel is null && vieja;
        if (_proteccion.Bloqueada != estabaBloqueada)
            Estado.Anotar("bomba", _proteccion.Bloqueada ? $"Nivel bajo ({pctNivel:0} %): bomba BLOQUEADA"
                                                         : $"Nivel recuperado ({pctNivel:0} %): bomba desbloqueada");

        bool quiereBomba = _modoBomba switch
        {
            ModoActuador.Encendido => true,
            ModoActuador.Apagado => false,
            _ => tocaRiego
        };
        // La protección por nivel gana SIEMPRE, incluso en manual: la bomba no trabaja en seco
        _hw.Bomba.Establecer(quiereBomba && !_proteccion.Bloqueada && !nivelDesconocido);
        _hw.Lamparas.Establecer(_modoLamparas switch
        {
            ModoActuador.Encendido => true,
            ModoActuador.Apagado => false,
            _ => periodoDeLuz
        });

        // ---------- Semáforos (mismas reglas que el panel anterior)
        var tAire = ev.EstadoDe(Magnitud.TemperaturaAire);
        var hAire = ev.EstadoDe(Magnitud.HumedadAire);
        EstadoVariable? estAire = tAire is null ? hAire : hAire is null ? tAire : tAire.Value.Peor(hAire.Value);
        var estTempAgua = ev.EstadoDe(Magnitud.TemperaturaAgua);
        EstadoVariable? nivelLed = cfg.NivelCalibrado ? estNivel : null;
        EstadoVariable? estAgua = estTempAgua is null ? nivelLed : nivelLed is null ? estTempAgua : estTempAgua.Value.Peor(nivelLed.Value);

        EstadoVariable? estLuz = null;
        string? notaLuz = null;
        if (ult.TryGetValue(Magnitud.Luminosidad, out var lux))
        {
            if (periodoDeLuz) estLuz = ev.EstadoDe(Magnitud.Luminosidad);
            else if (lux <= LuxNoche) { estLuz = EstadoVariable.Ideal; notaLuz = "Noche: está oscuro, la planta descansa"; }
            else { estLuz = EstadoVariable.Precaucion; notaLuz = $"Noche: hay {lux:0} lx, la planta debería estar a oscuras"; }
        }
        int fAgua = vieja ? 9 : lec!.FallasAgua, fLuz = vieja ? 9 : lec!.FallasLuz, fAire = vieja ? 9 : lec!.FallasAire;
        _semAgua.Decidir(estAgua, !vieja && !lec!.HayDs18b20 && pctNivel is null, fAgua);
        _semLuz.Decidir(estLuz, !vieja && !lec!.HayBh1750, fLuz);
        _semAire.Decidir(estAire, !vieja && !lec!.HayDht22, fAire);

        // ---------- Fotografía del estado para la web y la sincronización
        var lecturas = new Dictionary<string, object?>();
        foreach (var (mag, clave, _, sensor) in Variables)
        {
            var umbral = UmbralDe(cfg, mag, etapa);
            var res = ev.Resultados.FirstOrDefault(r => r.Medicion.Magnitud == mag);
            bool esLuz = mag == Magnitud.Luminosidad;
            lecturas[clave] = new
            {
                nombre = mag.Nombre(), unidad = mag.Unidad(), sensor,
                valor = ult.TryGetValue(mag, out var x) ? Math.Round(x, esLuz ? 0 : 1) : (double?)null,
                estado = esLuz ? estLuz?.Color() : res?.Estado.Color(),
                mensaje = esLuz && notaLuz is not null ? notaLuz : res?.Mensaje,
                error = errores.TryGetValue(mag, out var err) ? err : null,
                ideal = umbral is null ? null : new[] { umbral.Ideal.Min, umbral.Ideal.Max },
                tolerable = umbral is null ? null : new[] { umbral.Tolerable.Min, umbral.Tolerable.Max }
            };
        }
        string? mensajeNivel = pctNivel is not { } p ? null
            : !cfg.NivelCalibrado ? "Sin calibrar: calibra SECO y LLENO en la página :5001"
            : _proteccion.Bloqueada ? $"Nivel bajo: bomba detenida hasta llegar a {rNivel.IdealMin:0} %"
            : estNivel switch
            {
                EstadoVariable.Ideal => $"Nivel correcto (ideal {rNivel.IdealMin:0}–{rNivel.IdealMax:0} %)",
                EstadoVariable.Precaucion => $"Nivel bajando: rellena pronto (mínimo {rNivel.Min:0} %)",
                _ => $"Nivel crítico ({p:0} %): rellena el depósito"
            };
        lecturas["nivelAgua"] = new
        {
            nombre = "Nivel de agua", unidad = "%", sensor = "HW-038 + ADS1115",
            valor = pctNivel is { } pv ? Math.Round(pv, 0) : (double?)null,
            voltaje = volts is { } vv ? Math.Round(vv, 3) : (double?)null,
            estado = cfg.NivelCalibrado ? estNivel?.Color() : null,
            mensaje = mensajeNivel,
            error = vieja ? "Sin lecturas recientes del hilo de sensores" : lec!.ErrorNivel,
            ideal = new[] { rNivel.IdealMin, rNivel.IdealMax },
            tolerable = new[] { rNivel.Min, rNivel.Max },
            calibracion = new { seco = cfg.NivelSeco, lleno = cfg.NivelLleno, calibrado = cfg.NivelCalibrado }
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
        if (cfg.NivelCalibrado && estNivel is { } en && en != EstadoVariable.Ideal)
            alertas.Add(new { nivel = en == EstadoVariable.Critico || _proteccion.Bloqueada ? "critico" : "aviso",
                              titulo = $"Nivel de agua: {pctNivel:0} %", texto = mensajeNivel! });
        if (vieja)
            alertas.Add(new { nivel = "critico", titulo = "Sensores sin datos", texto = "El hilo de sensores no ha entregado lecturas en 30 s" });

        string? EstadoTexto(ModoActuador m) => m == ModoActuador.Automatico ? "auto" : m == ModoActuador.Encendido ? "on" : "off";
        var datos = new Dictionary<string, object?>
        {
            ["actualizado"] = ahora.ToString("s", Inv),
            ["simulado"] = Estado.Simulado,
            ["cultivo"] = new
            {
                planta = cfg.PlantaWeb ?? cultivo.Planta.Nombre,
                cientifico = cultivo.Planta.NombreCientifico,
                plantas = cultivo.NumeroPlantas,
                siembra = cultivo.FechaSiembra.ToString("yyyy-MM-dd", Inv),
                dia, etapa = etapa.Nombre, horasLuz,
                maduracion = ev.Maduracion.ToString(),
                porcentaje = cultivo.PorcentajeMaduracion(hoy),
                cosechaDesde = cultivo.CosechaDesde.ToString("yyyy-MM-dd", Inv),
                cosechaHasta = cultivo.CosechaHasta.ToString("yyyy-MM-dd", Inv),
                etapas = cultivo.Planta.Etapas.Select(e => new { nombre = e.Nombre, desde = e.DiaInicio, hasta = e.DiaFin, horasLuz = e.HorasLuz })
            },
            ["lecturas"] = lecturas,
            ["estadoGeneral"] = ev.Resultados.Count == 0 ? null : ev.EstadoGeneral.Color(),
            ["led"] = _semAgua.Color,
            ["actuadores"] = new
            {
                bomba = _hw.Bomba.Encendido, lamparas = _hw.Lamparas.Encendido, periodoDeLuz,
                riegoProgramado = tocaRiego, bombaBloqueada = _proteccion.Bloqueada || nivelDesconocido,
                modoBomba = EstadoTexto(_modoBomba), modoLamparas = EstadoTexto(_modoLamparas),
                manualHasta = _manualHasta?.ToString("s", Inv)
            },
            ["semaforos"] = new { agua = _semAgua.Color, luz = _semLuz.Color, aire = _semAire.Color },
            ["horario"] = new
            {
                inicioLuz = TimeSpan.FromHours(cfg.InicioLuz % 24).ToString(@"hh\:mm"),
                finLuz = TimeSpan.FromHours(finLuz % 24).ToString(@"hh\:mm"),
                horasLuz
            },
            ["riego"] = new
            {
                cicloMin = CicloRiegoMin, minutosAhora = minBomba,
                porcentajeAhora = Math.Round(minBomba * 100.0 / CicloRiegoMin),
                minutosDia = cfg.BombaDia, porcentajeDia = Math.Round(cfg.BombaDia * 100.0 / CicloRiegoMin),
                minutosNoche = cfg.BombaNoche, porcentajeNoche = Math.Round(cfg.BombaNoche * 100.0 / CicloRiegoMin)
            },
            ["alertas"] = alertas
        };

        double? Get(Magnitud m) => ult.TryGetValue(m, out var y) ? Math.Round(y, 2) : null;
        var registro = new Registro(ahora, Get(Magnitud.TemperaturaAgua), Get(Magnitud.TemperaturaAire),
            Get(Magnitud.HumedadAire), Get(Magnitud.Luminosidad), pctNivel is { } q ? Math.Round(q, 1) : null,
            etapa.Nombre, ev.Resultados.Count == 0 ? null : ev.EstadoGeneral.Color(), _semAgua.Color,
            _hw.Bomba.Encendido, _hw.Lamparas.Encendido);

        Estado.Publicar(new EstadoSistema(ahora, datos, registro, _modoBomba, _modoLamparas, _manualHasta));
    }

    private static Umbral? UmbralDe(Configuracion cfg, Magnitud m, EtapaCrecimiento etapa)
    {
        var bd = Variables.First(v => v.Mag == m).Bd;
        if (cfg.Rangos.TryGetValue(bd, out var r))
        {
            try { return Umbral.Crear(m, r.IdealMin, r.IdealMax, r.Min, r.Max); }
            catch (ArgumentException) { }
        }
        return etapa.Umbrales.TryGetValue(m, out var u) ? u : null;
    }

    private static EstadoVariable Clasificar(double v, RangoWeb r) =>
        v >= r.IdealMin && v <= r.IdealMax ? EstadoVariable.Ideal
        : v >= r.Min && v <= r.Max ? EstadoVariable.Precaucion
        : EstadoVariable.Critico;

    protected override void AlTerminar() => _hw.ApagarTodo();   // estado seguro al detener
}

/// <summary>Decide qué muestra un semáforo físico y recuerda el color para las páginas.</summary>
public sealed class ControlSemaforo
{
    private readonly IndicadorSemaforo _leds;
    private bool _encendido;

    public ControlSemaforo(IndicadorSemaforo leds) => _leds = leds;

    /// <summary>"verde", "amarillo", "rojo", "falla" (rojo parpadeando) o null (apagado).</summary>
    public string? Color { get; private set; }

    public void Decidir(EstadoVariable? estado, bool sinSensor, int fallasSeguidas)
    {
        if (sinSensor || fallasSeguidas >= 3) { Color = "falla"; return; }
        if (fallasSeguidas > 0) return;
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
