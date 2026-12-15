// Pruebas automáticas de la librería. No necesitan Raspberry: usan los buses simulados.
//   dotnet run --project tests/Hidroponia.Pruebas

using Hidroponia.Dominio;
using Hidroponia.Hardware;
using Hidroponia.Hardware.Indicadores;
using Hidroponia.Hardware.Relevadores;
using Hidroponia.Hardware.Sensores;
using Hidroponia.Hardware.Simulacion;

int correctas = 0, fallidas = 0;

void Prueba(string nombre, Action accion)
{
    try { accion(); correctas++; Console.WriteLine($"  ✔ {nombre}"); }
    catch (Exception ex) { fallidas++; Console.WriteLine($"  ✘ {nombre}\n      {ex.GetType().Name}: {ex.Message}"); }
}
void Igual<T>(T esperado, T real) { if (!EqualityComparer<T>.Default.Equals(esperado, real)) throw new Exception($"se esperaba {esperado}, se obtuvo {real}"); }
void Cerca(double esperado, double real, double tol = 0.05) { if (Math.Abs(esperado - real) > tol) throw new Exception($"se esperaba {esperado}, se obtuvo {real}"); }
void Lanza<TEx>(Action a) where TEx : Exception
{
    try { a(); } catch (TEx) { return; }
    throw new Exception($"se esperaba {typeof(TEx).Name}");
}

var lechuga = CatalogoPlantas.LechugaRomana;
var siembra = new DateOnly(2026, 9, 19);
var cultivo = new Cultivo("rack-1", lechuga, siembra, 12);
DateOnly Dia(int n) => siembra.AddDays(n);

Console.WriteLine("Dominio");
Prueba("Rango con mínimo mayor que máximo lanza error", () => Lanza<ArgumentException>(() => new Rango(5, 1)));
Prueba("Umbral: 18 y 22 °C son ideales (límites incluidos)", () =>
{
    var u = lechuga.UmbralPara(Magnitud.TemperaturaAgua, 0)!;
    Igual(EstadoVariable.Ideal, u.Clasificar(18)); Igual(EstadoVariable.Ideal, u.Clasificar(22));
});
Prueba("Umbral: 23 y 16 °C son precaución; 25.5 y 14 °C son críticos", () =>
{
    var u = lechuga.UmbralPara(Magnitud.TemperaturaAgua, 0)!;
    Igual(EstadoVariable.Precaucion, u.Clasificar(23)); Igual(EstadoVariable.Precaucion, u.Clasificar(16));
    Igual(EstadoVariable.Critico, u.Clasificar(25.5)); Igual(EstadoVariable.Critico, u.Clasificar(14));
});
Prueba("Umbral con ideal fuera del tolerable lanza error", () =>
    Lanza<ArgumentException>(() => Umbral.Crear(Magnitud.HumedadAire, 40, 90, 50, 80)));
Prueba("Planta con etapas no continuas lanza error", () => Lanza<ArgumentException>(() =>
    new Planta("X", "X", new[]
    {
        new EtapaCrecimiento("A", 0, 5, 12, Array.Empty<Umbral>()),
        new EtapaCrecimiento("B", 7, 10, 12, Array.Empty<Umbral>())
    }, 8, 10)));
Prueba("Lechuga: etapa según el día", () =>
{
    Igual("Germinación", lechuga.EtapaEnDia(0).Nombre);
    Igual("Plántula", lechuga.EtapaEnDia(10).Nombre);
    Igual("Crecimiento vegetativo", lechuga.EtapaEnDia(20).Nombre);
    Igual("Cosecha", lechuga.EtapaEnDia(35).Nombre);
    Igual("Cosecha", lechuga.EtapaEnDia(60).Nombre);
});
Prueba("Los umbrales cambian con la etapa (humedad en germinación vs. vegetativo)", () =>
{
    Igual(EstadoVariable.Ideal, lechuga.UmbralPara(Magnitud.HumedadAire, 2)!.Clasificar(80));
    Igual(EstadoVariable.Precaucion, lechuga.UmbralPara(Magnitud.HumedadAire, 20)!.Clasificar(80));
});
Prueba("Cultivo: días, maduración y ventana de cosecha", () =>
{
    Igual(15, cultivo.DiasDesdeSiembra(Dia(15)));
    Cerca(50, cultivo.PorcentajeMaduracion(Dia(15)));
    Cerca(100, cultivo.PorcentajeMaduracion(Dia(45)));
    Igual(EstadoMaduracion.EnCrecimiento, cultivo.Maduracion(Dia(29)));
    Igual(EstadoMaduracion.ListoParaCosechar, cultivo.Maduracion(Dia(30)));
    Igual(EstadoMaduracion.CosechaAtrasada, cultivo.Maduracion(Dia(41)));
    Igual(new DateOnly(2026, 10, 19), cultivo.CosechaDesde);
});
Prueba("Cultivo: fecha anterior a la siembra lanza error", () =>
    Lanza<ArgumentException>(() => cultivo.DiasDesdeSiembra(Dia(-1))));
Prueba("Evaluación: el estado general es el peor de todos", () =>
{
    var ahora = DateTime.Now;
    var ev = cultivo.Evaluar(new[]
    {
        new Medicion(Magnitud.TemperaturaAgua, 20, ahora, "t"),
        new Medicion(Magnitud.HumedadAire, 85, ahora, "h")
    }, Dia(20));
    Igual(EstadoVariable.Ideal, ev.EstadoDe(Magnitud.TemperaturaAgua));
    Igual(EstadoVariable.Critico, ev.EstadoGeneral);
});
Prueba("Evaluación: la luminosidad no se evalúa fuera del periodo de luz", () =>
{
    var ev = cultivo.Evaluar(new[] { new Medicion(Magnitud.Luminosidad, 0, DateTime.Now, "l") }, Dia(20), periodoDeLuz: false);
    Igual(0, ev.Resultados.Count);
});
Prueba("Reutilización: la albahaca usa los mismos modelos con otros umbrales", () =>
{
    var albahaca = new Cultivo("rack-2", CatalogoPlantas.Albahaca, siembra, 6);
    var ev = albahaca.Evaluar(new[] { new Medicion(Magnitud.TemperaturaAgua, 24, DateTime.Now, "t") }, Dia(20));
    Igual(EstadoVariable.Ideal, ev.EstadoGeneral);   // para la lechuga, 24 °C sería precaución
});

Console.WriteLine("\nSensores");
Prueba("DS18B20: interpreta t=21375 como 21.375 °C", () =>
    Cerca(21.375, Ds18b20.Interpretar("72 01 4b 46 7f ff 0e 10 57 : crc=57 YES\n72 01 4b 46 7f ff 0e 10 57 t=21375\n"), 0.0001));
Prueba("DS18B20: temperaturas negativas", () =>
    Cerca(-1.25, Ds18b20.Interpretar("a : crc=1 YES\na t=-1250"), 0.0001));
Prueba("DS18B20: CRC inválido lanza SensorException", () =>
    Lanza<SensorException>(() => Ds18b20.Interpretar("a : crc=1 NO\na t=21375")));
Prueba("DS18B20: descarta el valor de arranque de 85 °C", () =>
    Lanza<SensorException>(() => Ds18b20.Interpretar("a : crc=1 YES\na t=85000")));
Prueba("DS18B20: detecta dos sensores en el mismo cable y los lee por separado", () =>
{
    var bus = new OneWireSimulado().Agregar("28-aaaa", () => 19.5).Agregar("28-bbbb", () => 23.25).Agregar("10-cccc", () => 0);
    var ds = Ds18b20.Detectar(bus);
    Igual(2, ds.Count);
    Cerca(19.5, ds[0].LeerTemperatura(), 0.001);
    Cerca(23.25, ds[1].LeerTemperatura(), 0.001);
});
Prueba("DS18B20: sensor desconectado se reporta con IntentarLeer sin detener el programa", () =>
{
    var s = new Ds18b20(new OneWireSimulado(), "28-noexiste");
    Igual(false, s.IntentarLeer(out var m, out var error));
    Igual(0, m.Count);
    if (error is null) throw new Exception("debía haber mensaje de error");
});
Prueba("BH1750: convierte 0x0190 (400) en 333.3 lx", () => Cerca(333.3, Bh1750.Convertir(0x01, 0x90, ModoBh1750.AltaResolucionContinua)));
Prueba("BH1750: al iniciar manda 'encender' (0x01) y el modo (0x10)", () =>
{
    var dev = I2cSimulado.Bh1750(() => 1000);
    using var bh = new Bh1750(dev, esperar: _ => { });
    Igual(2, dev.Escrituras.Count);
    Igual((byte)0x01, dev.Escrituras[0][0]);
    Igual((byte)0x10, dev.Escrituras[1][0]);
    Cerca(1000, bh.LeerLux(), 1);
});
Prueba("BH1750: espera a que termine la primera medición", () =>
{
    var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
    int esperado = 0;
    using var bh = new Bh1750(I2cSimulado.Bh1750(() => 500), reloj: () => t0, esperar: ms => esperado = ms);
    bh.LeerLux();
    Igual(180, esperado);
});
Prueba("BH1750: Dispose libera el dispositivo I2C", () =>
{
    var dev = I2cSimulado.Bh1750(() => 1);
    new Bh1750(dev, esperar: _ => { }).Dispose();
    Igual(true, dev.Liberado);
});
Prueba("DHT22: entrega temperatura y humedad del aire", () =>
{
    var m = new Dht22(IioSimulado.Dht22(() => 23.4, () => 55.2), esperar: _ => { }).Leer();
    Igual(Magnitud.TemperaturaAire, m[0].Magnitud); Cerca(23.4, m[0].Valor);
    Igual(Magnitud.HumedadAire, m[1].Magnitud); Cerca(55.2, m[1].Valor);
});
Prueba("DHT22: reintenta cuando el kernel reporta error de lectura", () =>
{
    var iio = IioSimulado.Dht22(() => 20, () => 60);
    iio.FallosPendientes = 2;
    Cerca(20, new Dht22(iio, esperar: _ => { }).Leer()[0].Valor);
});
Prueba("DHT22: si falla todos los intentos lanza SensorException", () =>
{
    var iio = IioSimulado.Dht22(() => 20, () => 60);
    iio.FallosPendientes = 10;
    Lanza<SensorException>(() => new Dht22(iio, reintentos: 2, esperar: _ => { }).Leer());
});
Prueba("DHT22: no consulta el sensor más de una vez cada 2 s", () =>
{
    var t = new DateTime(2026, 1, 1, 12, 0, 0);
    var iio = IioSimulado.Dht22(() => 20, () => 60);
    var dht = new Dht22(iio, reloj: () => t, esperar: _ => { });
    dht.Leer(); int lecturas = iio.Lecturas;
    t = t.AddSeconds(1); dht.Leer();
    Igual(lecturas, iio.Lecturas);
    t = t.AddSeconds(2); dht.Leer();
    Igual(lecturas * 2, iio.Lecturas);
});
Prueba("DHT22: valor imposible (humedad 120 %) se rechaza", () =>
    Lanza<SensorException>(() => new Dht22(IioSimulado.Dht22(() => 20, () => 120), reintentos: 0, esperar: _ => { }).Leer()));

Console.WriteLine("\nActuadores");
Prueba("Relevador activo en bajo: inicia apagado (pin en alto) y enciende con 0 V", () =>
{
    var pin = new SalidaSimulada();
    var r = new RelevadorGpio("Bomba", pin);
    Igual(true, pin.Valor); Igual(false, r.Encendido);
    r.Encender();
    Igual(false, pin.Valor); Igual(true, r.Encendido);
});
Prueba("Relevador activo en alto: enciende con 3.3 V", () =>
{
    var pin = new SalidaSimulada();
    var r = new RelevadorGpio("Lámparas", pin, activoEnBajo: false);
    r.Encender();
    Igual(true, pin.Valor);
});
Prueba("Relevador: Dispose lo deja apagado", () =>
{
    var pin = new SalidaSimulada();
    var r = new RelevadorGpio("Bomba", pin);
    r.Encender(); r.Dispose();
    Igual(true, pin.Historial[^1]); Igual(true, pin.Liberada);
});
Prueba("PCF8574: canales 0 y 3 encendidos (activo en bajo) → byte 0xF6", () =>
{
    var dev = new I2cSimulado(0x20);
    var modulo = new ModuloRelevadoresPcf8574(dev);
    Igual((byte)0xFF, dev.Escrituras[0][0]);
    var c0 = modulo.Canal(0, "Bomba"); var c3 = modulo.Canal(3, "Ventilador");
    c0.Encender(); c3.Encender();
    Igual((byte)0xF6, modulo.EstadoCrudo);
    Igual(true, c3.Encendido);
    c0.Apagar();
    Igual((byte)0xF7, modulo.EstadoCrudo);
});
Prueba("PCF8574: no permite asignar dos veces el mismo canal", () =>
{
    var modulo = new ModuloRelevadoresPcf8574(new I2cSimulado(0x20));
    modulo.Canal(1, "A");
    Lanza<InvalidOperationException>(() => modulo.Canal(1, "B"));
});
Prueba("GPIO y PCF8574 se usan igual a través de IRelevador", () =>
{
    IRelevador[] todos = { new RelevadorGpio("Bomba", new SalidaSimulada()), new ModuloRelevadoresPcf8574(new I2cSimulado(0x20)).Canal(2, "Lámparas") };
    foreach (var r in todos) r.Establecer(true);
    Igual(true, todos.All(r => r.Encendido));
});
Prueba("Semáforo: enciende solo el LED del estado", () =>
{
    SalidaSimulada v = new(), a = new(), r = new();
    var s = new IndicadorSemaforo(v, a, r);
    s.Mostrar(EstadoVariable.Precaucion);
    Igual(false, v.Valor); Igual(true, a.Valor); Igual(false, r.Valor);
    s.Mostrar(EstadoVariable.Critico);
    Igual(false, a.Valor); Igual(true, r.Valor);
});

Console.WriteLine($"\n{correctas} pruebas correctas, {fallidas} fallidas.");
return fallidas == 0 ? 0 : 1;
