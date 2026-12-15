using System.Device.Gpio;

namespace Hidroponia.Hardware.Buses;

/// <summary>Salida digital real sobre un <see cref="GpioController"/> compartido.
/// La numeración es BCM (GPIO17), no el número físico del pin (11).</summary>
public sealed class SalidaGpio : ISalidaDigital
{
    private readonly GpioController _gpio;
    private bool _liberada;
    public int Pin { get; }
    public bool Valor { get; private set; }

    public SalidaGpio(GpioController gpio, int pin, bool valorInicial = false)
    {
        _gpio = gpio;
        Pin = pin;
        _gpio.OpenPin(pin, PinMode.Output);
        Escribir(valorInicial);
    }

    public void Escribir(bool alto)
    {
        if (_liberada) throw new ObjectDisposedException(nameof(SalidaGpio));
        _gpio.Write(Pin, alto ? PinValue.High : PinValue.Low);
        Valor = alto;
    }

    public void Dispose()
    {
        if (_liberada) return;
        _liberada = true;
        if (_gpio.IsPinOpen(Pin)) _gpio.ClosePin(Pin);
    }
}
