using System.Device.Gpio;
using Hidroponia.Hardware.Buses;
using Hidroponia.Hardware.Indicadores;
using Hidroponia.Hardware.Relevadores;

namespace Hidroponia.Hardware.Placa;

/// <summary>Punto de entrada al hardware real. Crea los buses y lleva el control de todo
/// lo que abre, para liberarlo en orden al terminar (los relevadores quedan apagados).</summary>
public sealed class PlacaRaspberry : IDisposable
{
    private readonly GpioController _gpio = new();
    private readonly List<IDisposable> _recursos = new();

    public ISalidaDigital Salida(int pinBcm, bool valorInicial = false)
        => Registrar(new SalidaGpio(_gpio, pinBcm, valorInicial));

    public IDispositivoI2c I2c(int direccion, int bus = PinesHidroponia.BusI2c)
        => Registrar(new DispositivoI2cLinux(bus, direccion));

    public IBusOneWire OneWire(string ruta = OneWireSysfs.RutaPorDefecto) => new OneWireSysfs(ruta);

    public IFuenteIio Iio(int dispositivo = 0) => new IioSysfs(dispositivo);

    public RelevadorGpio Relevador(string nombre, int pinBcm, bool activoEnBajo = true)
        => Registrar(new RelevadorGpio(nombre, Salida(pinBcm, valorInicial: activoEnBajo), activoEnBajo));

    public IndicadorSemaforo Semaforo(int verde = PinesHidroponia.LedVerde,
                                      int amarillo = PinesHidroponia.LedAmarillo,
                                      int rojo = PinesHidroponia.LedRojo)
        => Registrar(new IndicadorSemaforo(Salida(verde), Salida(amarillo), Salida(rojo)));

    private T Registrar<T>(T recurso) where T : IDisposable
    {
        _recursos.Add(recurso);
        return recurso;
    }

    public void Dispose()
    {
        for (int i = _recursos.Count - 1; i >= 0; i--)
        {
            try { _recursos[i].Dispose(); } catch (Exception) { /* seguir liberando */ }
        }
        _recursos.Clear();
        _gpio.Dispose();
    }
}
