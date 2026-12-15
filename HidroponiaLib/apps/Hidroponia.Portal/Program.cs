// PORTAL DEL RACK «firulais» · http://10.42.0.1:8000
// Equipo 8 · Tópicos Avanzados de Programación · TESE
//
// Una sola página para manejar todo lo que corre en la Raspberry sin escribir comandos:
//   · Elegir quién controla los GPIO (centro de control, control del rack o panel anterior).
//   · Iniciar / detener / reiniciar los demás servicios (dashboard Flask, puerta automática).
//   · Probar el hardware (relevadores, semáforos y sensores) con un botón.
//   · Ver los registros de cada servicio, el estado de la Raspberry, reiniciarla o apagarla.
// Las acciones piden el mismo PIN del centro de control (/etc/hidroponia/centro.env).
// Los comandos de systemd se ejecutan con sudo -n y SOLO los que permite /etc/sudoers.d/hidroponia-portal.
//
//   dotnet Hidroponia.Portal.dll              → Raspberry
//   dotnet Hidroponia.Portal.dll --demo       → computadora de desarrollo (servicios y hardware simulados)

using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Hidroponia.CentroControl;
using Hidroponia.Hardware.Sensores;

bool demo = args.Contains("--demo");
int puerto = args.SkipWhile(a => a != "--puerto").Skip(1).Select(int.Parse).FirstOrDefault(8000);
var portal = new Portal(demo);
var srv = new HttpListener();
srv.Prefixes.Add($"http://*:{puerto}/");
srv.Start();
Console.WriteLine($"Portal del rack en http://localhost:{puerto}  (celular: http://10.42.0.1:{puerto}){(demo ? "  · MODO DEMO" : "")}");
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); srv.Stop(); };
while (!cts.IsCancellationRequested)
{
    HttpListenerContext ctx;
    try { ctx = srv.GetContext(); } catch { break; }
    ThreadPool.QueueUserWorkItem(_ => portal.Atender(ctx));
}

/// <summary>Un servicio de systemd que el portal conoce.</summary>
public sealed record Servicio(string Clave, string Unidad, string Nombre, string Descripcion, int? Puerto, bool Gpio);

public sealed class Portal
{
    public static readonly Servicio[] Servicios =
    {
        new("centro", "hidroponia-centro", "Centro de control", "4 hilos: sensores, reglas, web con PIN y sincronización (SQLite y nube)", 8080, true),
        new("rack", "hidroponia-rack", "Control del rack (Eric)", "Lógica de la puerta automática: riego por ciclos, bloqueo por nivel, lámparas y ventilación", 8091, true),
        new("panel", "hidroponia-panel", "Panel anterior", "Primera versión del control (página en el puerto 80)", 80, true),
        new("web", "hidroponia-web", "Dashboard Flask", "Consulta de SQLite, rangos editables y calibración del nivel", 5001, false),
        new("puerta", "hidroponia-puerta", "Puerta automática", "Simulación en C# con 3 hilos (sin hardware)", 8090, false),
        new("figuras", "hidroponia-figuras", "Editor de figuras", "Computación gráfica: figuras geométricas con bindeo a datos del rack", 8092, false),
        new("portal", "hidroponia-portal", "Portal", "Esta página", 8000, false),
    };

    private readonly bool _demo;
    private readonly Credenciales _cred = new();
    private readonly Sesiones _sesiones = new();
    private readonly Dictionary<string, (bool Activo, bool Habilitado)> _falsos = new();   // solo --demo
    private readonly string _carpetaRack;
    private int _pruebaEnCurso;                    // 0 o 1 (Interlocked): una prueba de hardware a la vez
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public Portal(bool demo)
    {
        _demo = demo;
        _carpetaRack = Environment.GetEnvironmentVariable("RACK_DIR")
                       ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "rack");
        if (demo)
        {
            foreach (var s in Servicios) _falsos[s.Clave] = (s.Clave is "centro" or "web" or "puerta" or "figuras" or "portal", s.Clave is "centro" or "web" or "puerta" or "figuras" or "portal");
            Directory.CreateDirectory(_carpetaRack = Path.Combine(Path.GetTempPath(), "rack-demo"));
        }
    }

    // ================================================================== HTTP
    public void Atender(HttpListenerContext ctx)
    {
        var q = ctx.Request;
        string ip = q.RemoteEndPoint?.Address.ToString() ?? "?";
        try
        {
            switch (q.HttpMethod, q.Url!.AbsolutePath)
            {
                case ("GET", "/"):
                    Enviar(ctx, 200, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")), "text/html; charset=utf-8");
                    return;
                case ("GET", "/api/resumen"):
                    Responder(ctx, 200, Resumen());
                    return;
                case ("POST", "/api/login"):
                    Login(ctx, ip);
                    return;
                case ("POST", "/api/logout"):
                    _sesiones.Cerrar(Token(q));
                    Responder(ctx, 200, new { ok = true });
                    return;
            }
            // Todo lo demás necesita sesión
            if (!_sesiones.Valida(Token(q), ip)) { Responder(ctx, 401, new { error = "Escribe el PIN del operador" }); return; }
            string cuerpo = new StreamReader(q.InputStream).ReadToEnd().Trim();
            switch (q.HttpMethod, q.Url.AbsolutePath)
            {
                case ("POST", "/api/modo"): Responder(ctx, 200, CambiarModo(cuerpo)); break;
                case ("POST", "/api/servicio"): Responder(ctx, 200, AccionServicio(cuerpo)); break;
                case ("POST", "/api/rack-demo"): Responder(ctx, 200, RackDemo(cuerpo == "on")); break;
                case ("POST", "/api/prueba"): Responder(ctx, 200, Prueba(cuerpo)); break;
                case ("POST", "/api/sistema"): Responder(ctx, 200, Sistema(cuerpo)); break;
                case ("GET", "/api/nube"): Responder(ctx, 200, EstadoNube()); break;
                case ("POST", "/api/nube"): Responder(ctx, 200, GuardarToken(cuerpo)); break;
                case ("POST", "/api/nube-borrar"): Responder(ctx, 200, BorrarToken()); break;
                case ("GET", "/api/registros"): Responder(ctx, 200, Registros(q.QueryString["clave"] ?? "")); break;
                default: Responder(ctx, 404, new { error = "No existe" }); break;
            }
        }
        catch (Exception ex)
        {
            try { Responder(ctx, 500, new { error = ex.Message }); } catch { /* el navegador cerró */ }
        }
    }

    private void Login(HttpListenerContext ctx, string ip)
    {
        if (!_cred.HayPin && !_demo) { Responder(ctx, 403, new { error = "Falta configurar el PIN (vuelve a ejecutar el instalador)" }); return; }
        int espera = _sesiones.SegundosBloqueada(ip);
        if (espera > 0) { Responder(ctx, 429, new { error = $"Demasiados intentos. Espera {espera} s" }); return; }
        var pin = new StreamReader(ctx.Request.InputStream).ReadToEnd().Trim();
        bool ok = _demo && !_cred.HayPin ? pin == "1234" : _cred.PinCorrecto(pin);
        if (!ok) { _sesiones.Fallo(ip); Thread.Sleep(400); Responder(ctx, 401, new { error = "PIN incorrecto" }); return; }
        Responder(ctx, 200, new { token = _sesiones.Crear(ip), minutos = (int)Sesiones.Duracion.TotalMinutes });
    }

    // ================================================================== RESUMEN
    private object Resumen()
    {
        var servicios = Servicios.Select(s =>
        {
            var (instalado, activo, habilitado) = EstadoDe(s);
            return new { s.Clave, s.Nombre, s.Descripcion, s.Puerto, s.Gpio, instalado, activo, habilitado };
        }).ToList();
        string modo = servicios.FirstOrDefault(s => s.Gpio && s.activo)?.Clave ?? "ninguno";
        return new
        {
            equipo = Environment.MachineName,
            hora = DateTime.Now.ToString("s"),
            demo = _demo,
            pinConfigurado = _cred.HayPin || _demo,
            modo,
            rackDemo = File.Exists(Path.Combine(_carpetaRack, "demo.flag")),
            pruebaEnCurso = Volatile.Read(ref _pruebaEnCurso) == 1,
            servicios,
            sistema = InfoSistema()
        };
    }

    private object InfoSistema()
    {
        double? temp = null;
        try { temp = double.Parse(File.ReadAllText("/sys/class/thermal/thermal_zone0/temp").Trim()) / 1000; } catch { }
        double? encendidoH = null;
        try { encendidoH = double.Parse(File.ReadAllText("/proc/uptime").Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture) / 3600; } catch { }
        string? carga = null;
        try { carga = string.Join(" ", File.ReadAllText("/proc/loadavg").Split(' ').Take(3)); } catch { }
        long? memTotal = null, memLibre = null;
        try
        {
            foreach (var l in File.ReadLines("/proc/meminfo"))
            {
                if (l.StartsWith("MemTotal:")) memTotal = long.Parse(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024;
                if (l.StartsWith("MemAvailable:")) memLibre = long.Parse(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024;
            }
        }
        catch { }
        var disco = DriveInfo.GetDrives().FirstOrDefault(d => d.Name == "/");
        var ips = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => new { interfaz = n.Name, ip = a.Address.ToString() }))
            .ToList();
        if (_demo)
        {
            temp ??= 47.2; encendidoH ??= 5.4; carga ??= "0.31 0.28 0.25"; memTotal ??= 1848; memLibre ??= 1210;
            if (!ips.Any(i => i.ip == "10.42.0.1")) ips.Insert(0, new { interfaz = "wlan0", ip = "10.42.0.1" });
        }
        return new
        {
            tempCpu = temp, encendidoHoras = encendidoH, carga, memTotalMb = memTotal, memLibreMb = memLibre,
            discoTotalGb = disco is null ? (double?)null : Math.Round(disco.TotalSize / 1e9, 1),
            discoLibreGb = disco is null ? (double?)null : Math.Round(disco.AvailableFreeSpace / 1e9, 1),
            ips
        };
    }

    // ================================================================== SERVICIOS
    private (bool Instalado, bool Activo, bool Habilitado) EstadoDe(Servicio s)
    {
        if (_demo) lock (_falsos) { var f = _falsos[s.Clave]; return (true, f.Activo, f.Habilitado); }
        bool instalado = File.Exists($"/etc/systemd/system/{s.Unidad}.service") || File.Exists($"/lib/systemd/system/{s.Unidad}.service");
        if (!instalado) return (false, false, false);
        return (true, Ejecutar("systemctl", "is-active", s.Unidad).Salida.Trim() == "active",
                      Ejecutar("systemctl", "is-enabled", s.Unidad).Salida.Trim() == "enabled");
    }

    /// <summary>systemctl con sudo -n: si la regla de sudoers no existe, falla en lugar de pedir contraseña.</summary>
    private (bool Ok, string Mensaje) Systemctl(string accion, Servicio s)
    {
        if (_demo)
        {
            lock (_falsos)
            {
                var f = _falsos[s.Clave];
                _falsos[s.Clave] = accion switch
                {
                    "start" or "restart" => (true, f.Habilitado),
                    "stop" => (false, f.Habilitado),
                    "enable" => (f.Activo, true),
                    "disable" => (f.Activo, false),
                    _ => f
                };
            }
            return (true, "");
        }
        var r = Ejecutar("sudo", "-n", "systemctl", accion, s.Unidad);
        return (r.Codigo == 0, r.Salida.Trim());
    }

    private object CambiarModo(string modo)
    {
        if (modo != "ninguno" && !Servicios.Any(s => s.Gpio && s.Clave == modo)) return new { ok = false, mensaje = "Modo desconocido" };
        if (Volatile.Read(ref _pruebaEnCurso) == 1) return new { ok = false, mensaje = "Espera a que termine la prueba de hardware" };
        var pasos = new List<string>();
        // Primero se apagan los otros dueños de los GPIO: nunca dos programas manejan los mismos relevadores
        foreach (var s in Servicios.Where(s => s.Gpio && s.Clave != modo && EstadoDe(s).Instalado))
        {
            Systemctl("stop", s); Systemctl("disable", s);
            pasos.Add($"{s.Nombre}: detenido");
        }
        if (modo == "ninguno") return new { ok = true, mensaje = "Ningún programa controla los relevadores", pasos };
        var elegido = Servicios.First(s => s.Clave == modo);
        if (!EstadoDe(elegido).Instalado) return new { ok = false, mensaje = $"{elegido.Nombre} no está instalado", pasos };
        var en = Systemctl("enable", elegido);
        var ini = Systemctl("start", elegido);
        pasos.Add($"{elegido.Nombre}: {(ini.Ok ? "iniciado y activado al encender" : "no se pudo iniciar")}");
        return new { ok = en.Ok && ini.Ok, mensaje = ini.Ok ? $"Ahora controla el rack: {elegido.Nombre}" : AyudaSudo(ini.Mensaje), pasos };
    }

    private object AccionServicio(string cuerpo)
    {
        var partes = cuerpo.Split(':');
        if (partes.Length != 2) return new { ok = false, mensaje = "Petición inválida" };
        var s = Servicios.FirstOrDefault(x => x.Clave == partes[0]);
        string? accion = partes[1] switch { "iniciar" => "start", "detener" => "stop", "reiniciar" => "restart", _ => null };
        if (s is null || accion is null) return new { ok = false, mensaje = "Servicio o acción desconocidos" };
        if (s.Clave == "portal") return new { ok = false, mensaje = "El portal no se puede detener desde sí mismo" };
        if (s.Gpio && accion == "start") return new { ok = false, mensaje = "Para los programas que manejan relevadores usa «Quién controla el rack»" };
        if (!EstadoDe(s).Instalado) return new { ok = false, mensaje = $"{s.Nombre} no está instalado" };
        var r = Systemctl(accion, s);
        if (r.Ok && accion == "start") Systemctl("enable", s);
        if (r.Ok && accion == "stop" && !s.Gpio) Systemctl("disable", s);
        return new { ok = r.Ok, mensaje = r.Ok ? $"{s.Nombre}: {partes[1]} ✓" : AyudaSudo(r.Mensaje) };
    }

    private object RackDemo(bool activar)
    {
        var flag = Path.Combine(_carpetaRack, "demo.flag");
        if (activar) File.WriteAllText(flag, "tiempos cortos: riego 15 s / pausa 30 s\n"); else File.Delete(flag);
        var rack = Servicios.First(s => s.Clave == "rack");
        if (EstadoDe(rack).Activo) Systemctl("restart", rack);
        return new { ok = true, mensaje = activar ? "Control del rack en modo demostración (riego 15 s / pausa 30 s)" : "Control del rack con tiempos normales (riego 15 min cada hora)" };
    }

    private object Registros(string clave)
    {
        var s = Servicios.FirstOrDefault(x => x.Clave == clave);
        if (s is null) return new { ok = false, lineas = Array.Empty<string>() };
        if (_demo)
            return new { ok = true, lineas = new[] { $"{DateTime.Now:yyyy-MM-ddTHH:mm:ss} firulais systemd[1]: Started {s.Unidad}.service.",
                                                     $"{DateTime.Now:yyyy-MM-ddTHH:mm:ss} firulais dotnet[812]: (modo demo: aquí aparecen los registros reales)" } };
        var r = Ejecutar("journalctl", "-u", s.Unidad, "-n", "150", "--no-pager", "-o", "short-iso");
        if (r.Codigo != 0 || r.Salida.Contains("No journal files") || r.Salida.Contains("not seeing messages"))
            r = Ejecutar("sudo", "-n", "journalctl", "-u", s.Unidad, "-n", "150", "--no-pager", "-o", "short-iso");
        return new { ok = r.Codigo == 0, lineas = r.Salida.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(150) };
    }

    private object Sistema(string accion)
    {
        string? cmd = accion switch { "reiniciar" => "reboot", "apagar" => "poweroff", _ => null };
        if (cmd is null) return new { ok = false, mensaje = "Acción desconocida" };
        if (_demo) return new { ok = true, mensaje = $"(demo) La Raspberry se {(cmd == "reboot" ? "reiniciaría" : "apagaría")}" };
        // Se ejecuta 2 s después para alcanzar a contestar la página
        ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(2000); Ejecutar("sudo", "-n", "systemctl", cmd); });
        return new { ok = true, mensaje = cmd == "reboot" ? "Reiniciando… vuelve a abrir la página en 1 minuto" : "Apagando… espera a que el LED verde deje de parpadear antes de desconectar" };
    }

    // ================================================================== PRUEBAS DE HARDWARE
    private object Prueba(string tipo)
    {
        if (tipo is not ("relevadores" or "semaforos" or "sensores" or "todo")) return new { ok = false, mensaje = "Prueba desconocida", pasos = Array.Empty<string>() };
        if (Interlocked.Exchange(ref _pruebaEnCurso, 1) == 1) return new { ok = false, mensaje = "Ya hay una prueba en curso", pasos = Array.Empty<string>() };
        var pasos = new List<string>();
        Servicio? dueño = Servicios.FirstOrDefault(s => s.Gpio && EstadoDe(s).Activo);
        HardwareRack? hw = null;
        try
        {
            if (dueño is not null)
            {
                Systemctl("stop", dueño);
                pasos.Add($"Se detuvo «{dueño.Nombre}» para liberar los GPIO");
                Thread.Sleep(1500);
            }
            hw = new HardwareRack(simulado: _demo);
            if (tipo is "sensores" or "todo" or "relevadores") Sensores(hw, pasos, out _);
            if (tipo is "semaforos" or "todo")
            {
                foreach (var (n, sem) in new[] { ("AGUA", hw.Salidas.LedAgua), ("LUZ", hw.Salidas.LedLuz), ("AIRE", hw.Salidas.LedAire) })
                {
                    sem.Probar(450);
                    pasos.Add($"Semáforo {n}: verde → amarillo → rojo (revisa que se hayan encendido los 3)");
                }
            }
            if (tipo is "relevadores" or "todo")
            {
                Sensores(hw, new List<string>(), out var nivel);
                if (nivel is < 20) pasos.Add($"K1 bomba: NO se probó porque el nivel está en {nivel:0} % (la bomba no trabaja en seco)");
                else
                {
                    hw.Salidas.Bomba.Encender(); Thread.Sleep(2000); hw.Salidas.Bomba.Apagar();
                    pasos.Add("K1 bomba: encendido 2 s y apagado (debió oírse clic-clic)");
                }
                hw.Salidas.Lamparas.Encender(); Thread.Sleep(2000); hw.Salidas.Lamparas.Apagar();
                pasos.Add("K2 lámparas: encendido 2 s y apagado (la tira LED debió prender)");
            }
            return new { ok = true, mensaje = "Prueba terminada", pasos };
        }
        catch (Exception ex)
        {
            pasos.Add("Error: " + ex.Message);
            return new { ok = false, mensaje = "La prueba no terminó", pasos };
        }
        finally
        {
            try { hw?.Salidas.ApagarTodo(); } catch { }
            hw?.Dispose();
            if (dueño is not null)
            {
                var r = Systemctl("start", dueño);
                pasos.Add(r.Ok ? $"Se volvió a iniciar «{dueño.Nombre}»" : $"No se pudo reiniciar «{dueño.Nombre}»: {r.Mensaje}");
            }
            Volatile.Write(ref _pruebaEnCurso, 0);
        }
    }

    private static void Sensores(HardwareRack hw, List<string> pasos, out double? nivel)
    {
        nivel = null;
        try
        {
            var sondas = Ds18b20.Detectar(hw.Entradas.OneWire);
            pasos.Add(sondas.Count == 0 ? "DS18B20 (agua): no detectado — revisa GPIO4 y la resistencia de 4.7 kΩ"
                                        : $"DS18B20 (agua): {sondas[0].LeerTemperatura():0.0} °C ✓");
        }
        catch (Exception ex) { pasos.Add("DS18B20 (agua): error — " + ex.Message); }
        try
        {
            if (hw.Entradas.Iio is not { Disponible: true }) pasos.Add("DHT22 (aire): no detectado — revisa dtoverlay=dht11,gpiopin=23 en config.txt");
            else if (new Dht22(hw.Entradas.Iio).IntentarLeer(out var ms, out var err))
                pasos.Add("DHT22 (aire): " + string.Join(" · ", ms.Select(m => m.Magnitud == Hidroponia.Dominio.Magnitud.HumedadAire ? $"{m.Valor:0} % HR" : $"{m.Valor:0.0} °C")) + " ✓");
            else pasos.Add("DHT22 (aire): no respondió — " + err);
        }
        catch (Exception ex) { pasos.Add("DHT22 (aire): error — " + ex.Message); }
        try { using var bh = hw.Entradas.CrearBh1750(); pasos.Add($"BH1750 (luz): {bh.LeerLux():0} lx ✓"); }
        catch (Exception ex) { pasos.Add("BH1750 (luz): no responde en 0x23 — " + ex.Message); }
        try
        {
            using var n = hw.Entradas.CrearNivel();
            double v = n.LeerVoltaje();
            nivel = SensorNivelAgua.Porcentaje(v, 0.05, 1.50);
            pasos.Add($"Nivel HW-038 + ADS1115: {v:0.00} V ≈ {nivel:0} % ✓");
        }
        catch (Exception ex) { pasos.Add("Nivel HW-038 + ADS1115: no responde en 0x48 — " + ex.Message); }
    }

    // ================================================================== NUBE (token de GitHub)
    // El token nunca pasa por la línea de comandos ni se guarda en el portal: se entrega por la entrada
    // estándar a /usr/local/sbin/hidroponia-token (root), que lo prueba contra GitHub y lo escribe en
    // /etc/hidroponia/centro.env (600). El portal solo sabe si hay token o no.
    private const string Ayudante = "/usr/local/sbin/hidroponia-token";
    private string? _tokenDemo;

    private object EstadoNube()
    {
        string repo = Environment.GetEnvironmentVariable("GITHUB_REPO") is { Length: > 0 } r ? r : "alanibanpontovazquez-hash/hidroponia-firulais";
        string pagina = $"https://{repo.Split('/')[0]}.github.io/{repo.Split('/')[1]}/";
        bool configurado = _demo ? _tokenDemo is not null : Ejecutar("sudo", "-n", Ayudante, "--estado").Salida.Trim() == "configurado";
        return new { repo, pagina, configurado };
    }

    private object GuardarToken(string token)
    {
        token = token.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(token, "^(github_pat_[A-Za-z0-9_]{20,255}|ghp_[A-Za-z0-9]{30,60})$"))
            return new { ok = false, mensaje = "Eso no parece un token de GitHub (empieza con github_pat_ o ghp_)" };
        if (_demo) { _tokenDemo = "x"; return new { ok = true, mensaje = "(demo) Token guardado y probado ✓" }; }
        var r = Ejecutar("sudo", new[] { "-n", Ayudante, "--guardar" }, entrada: token + "\n");
        var linea = r.Salida.Trim().Split('\n').LastOrDefault() ?? "";
        return new { ok = r.Codigo == 0, mensaje = r.Codigo == 0 ? linea : AyudaSudo(linea) };
    }

    private object BorrarToken()
    {
        if (_demo) { _tokenDemo = null; return new { ok = true, mensaje = "(demo) Token borrado" }; }
        var r = Ejecutar("sudo", "-n", Ayudante, "--borrar");
        return new { ok = r.Codigo == 0, mensaje = r.Codigo == 0 ? "Token borrado: la Raspberry deja de subir datos a la nube" : AyudaSudo(r.Salida) };
    }

    // ================================================================== UTILIDADES
    private static string AyudaSudo(string m) =>
        m.Contains("password") || m.Contains("contraseña") || m.Contains("sudo")
            ? "Falta el permiso del portal: vuelve a ejecutar INSTALAR_EN_RASPBERRY.bat" : (m.Length > 0 ? m : "No se pudo completar");

    private static (int Codigo, string Salida) Ejecutar(string archivo, params string[] argumentos) => Ejecutar(archivo, argumentos, null);

    private static (int Codigo, string Salida) Ejecutar(string archivo, string[] argumentos, string? entrada)
    {
        try
        {
            var psi = new ProcessStartInfo(archivo) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = entrada is not null, UseShellExecute = false };
            foreach (var a in argumentos) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            if (entrada is not null) { p.StandardInput.Write(entrada); p.StandardInput.Close(); }
            var salida = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(25000)) { try { p.Kill(true); } catch { } return (-1, "Tiempo agotado"); }
            return (p.ExitCode, salida.Result + error.Result);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    private static string? Token(HttpListenerRequest q) =>
        q.Headers["Authorization"] is { } h && h.StartsWith("Bearer ", StringComparison.Ordinal) ? h[7..].Trim() : null;

    private static void Responder(HttpListenerContext ctx, int codigo, object datos) =>
        Enviar(ctx, codigo, JsonSerializer.SerializeToUtf8Bytes(datos, Json), "application/json; charset=utf-8");

    private static void Enviar(HttpListenerContext ctx, int codigo, byte[] cuerpo, string tipo)
    {
        ctx.Response.StatusCode = codigo;
        ctx.Response.ContentType = tipo;
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.OutputStream.Write(cuerpo);
        ctx.Response.Close();
    }
}
