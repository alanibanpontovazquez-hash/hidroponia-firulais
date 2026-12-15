using Hidroponia.Hardware.Buses;

namespace Hidroponia.Hardware.Relevadores;

/// <summary>Módulo de hasta 8 relevadores controlado por un expansor I2C PCF8574.
/// Ahorra pines GPIO: los 8 relevadores usan solo SDA y SCL, compartidos con el BH1750.
/// Cada canal se entrega como un <see cref="IRelevador"/> igual que uno por GPIO.</summary>
public sealed class ModuloRelevadoresPcf8574 : IDisposable
{
    public const int DireccionPorDefecto = 0x20;
    public const int Canales = 8;

    private readonly IDispositivoI2c _dispositivo;
    private readonly bool _activoEnBajo;
    private readonly HashSet<int> _usados = new();
    private byte _estado;   // nivel real de cada pin del PCF8574

    public ModuloRelevadoresPcf8574(IDispositivoI2c dispositivo, bool activoEnBajo = true)
    {
        _dispositivo = dispositivo;
        _activoEnBajo = activoEnBajo;
        _estado = activoEnBajo ? (byte)0xFF : (byte)0x00;   // todos apagados
        Enviar();
    }

    /// <summary>Byte que se manda al PCF8574 (útil para depurar).</summary>
    public byte EstadoCrudo => _estado;

    public IRelevador Canal(int numero, string nombre)
    {
        if (numero is < 0 or >= Canales) throw new ArgumentOutOfRangeException(nameof(numero), "Canal de 0 a 7.");
        if (!_usados.Add(numero)) throw new InvalidOperationException($"El canal {numero} ya está asignado.");
        return new CanalPcf8574(this, numero, nombre);
    }

    private void Establecer(int canal, bool encendido)
    {
        bool alto = encendido != _activoEnBajo;
        _estado = alto ? (byte)(_estado | (1 << canal)) : (byte)(_estado & ~(1 << canal));
        Enviar();
    }

    private bool Leer(int canal) => (((_estado >> canal) & 1) == 1) != _activoEnBajo;

    private void Enviar() => _dispositivo.Escribir(new[] { _estado });

    public void Dispose()
    {
        try
        {
            _estado = _activoEnBajo ? (byte)0xFF : (byte)0x00;
            Enviar();
        }
        catch (SensorException) { }
        _dispositivo.Dispose();
    }

    private sealed class CanalPcf8574 : IRelevador
    {
        private readonly ModuloRelevadoresPcf8574 _modulo;
        private readonly int _canal;

        public CanalPcf8574(ModuloRelevadoresPcf8574 modulo, int canal, string nombre)
        {
            _modulo = modulo;
            _canal = canal;
            Nombre = nombre;
        }

        public string Nombre { get; }
        public bool Encendido => _modulo.Leer(_canal);
        public void Encender() => _modulo.Establecer(_canal, true);
        public void Apagar() => _modulo.Establecer(_canal, false);
    }
}
