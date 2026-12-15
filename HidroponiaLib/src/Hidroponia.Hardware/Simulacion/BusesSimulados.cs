using System.Globalization;
using Hidroponia.Hardware.Buses;

namespace Hidroponia.Hardware.Simulacion;

/// <summary>Bus 1-Wire falso: genera el mismo texto que el kernel para cada sensor.
/// Permite probar los drivers en cualquier computadora, sin Raspberry.</summary>
public sealed class OneWireSimulado : IBusOneWire
{
    private readonly Dictionary<string, Func<double>> _sensores = new();

    /// <summary>Si es true, la siguiente lectura responde con CRC inválido.</summary>
    public bool FallarSiguienteCrc { get; set; }

    public OneWireSimulado Agregar(string id, Func<double> temperatura)
    {
        _sensores[id] = temperatura;
        return this;
    }

    public IReadOnlyList<string> ListarDispositivos(string familia)
        => _sensores.Keys.Where(k => k.StartsWith(familia + "-", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToList();

    public string LeerDatos(string idDispositivo)
    {
        if (!_sensores.TryGetValue(idDispositivo, out var temperatura))
            throw new SensorException($"No se pudo leer el dispositivo 1-Wire {idDispositivo}. ¿Está conectado?");
        string crc = FallarSiguienteCrc ? "NO" : "YES";
        FallarSiguienteCrc = false;
        int milesimas = (int)Math.Round(temperatura() * 1000);
        return $"72 01 4b 46 7f ff 0e 10 57 : crc=57 {crc}\n72 01 4b 46 7f ff 0e 10 57 t={milesimas.ToString(CultureInfo.InvariantCulture)}\n";
    }
}

/// <summary>Dispositivo I2C falso: guarda lo que se le escribe y responde con una función.</summary>
public sealed class I2cSimulado : IDispositivoI2c
{
    private readonly Func<byte[]> _respuesta;
    public List<byte[]> Escrituras { get; } = new();
    public int Lecturas { get; private set; }
    public int Bus { get; }
    public int Direccion { get; }
    public bool Liberado { get; private set; }

    public I2cSimulado(int direccion, Func<byte[]>? respuesta = null, int bus = 1)
    {
        Direccion = direccion;
        Bus = bus;
        _respuesta = respuesta ?? (() => Array.Empty<byte>());
    }

    /// <summary>Simula un BH1750 que mide los lux indicados.</summary>
    public static I2cSimulado Bh1750(Func<double> lux, int direccion = 0x23) => new(direccion, () =>
    {
        int crudo = Math.Clamp((int)Math.Round(lux() * 1.2), 0, 0xFFFF);
        return new[] { (byte)(crudo >> 8), (byte)(crudo & 0xFF) };
    });

    public void Escribir(ReadOnlySpan<byte> datos) => Escrituras.Add(datos.ToArray());

    public void Leer(Span<byte> destino)
    {
        Lecturas++;
        var r = _respuesta();
        for (int i = 0; i < destino.Length; i++) destino[i] = i < r.Length ? r[i] : (byte)0;
    }

    public void Dispose() => Liberado = true;
}

/// <summary>Fuente IIO falsa (por ejemplo, para el DHT22). Puede simular fallos de lectura.</summary>
public sealed class IioSimulado : IFuenteIio
{
    private readonly Dictionary<string, Func<string>> _canales = new();
    public int FallosPendientes { get; set; }
    public int Lecturas { get; private set; }
    public bool Disponible => true;

    public IioSimulado Canal(string nombre, Func<string> valor)
    {
        _canales[nombre] = valor;
        return this;
    }

    /// <summary>Simula un DHT22 leído por el driver del kernel.</summary>
    public static IioSimulado Dht22(Func<double> temperatura, Func<double> humedad) => new IioSimulado()
        .Canal("in_temp_input", () => ((int)Math.Round(temperatura() * 1000)).ToString(CultureInfo.InvariantCulture))
        .Canal("in_humidityrelative_input", () => ((int)Math.Round(humedad() * 1000)).ToString(CultureInfo.InvariantCulture));

    public string Leer(string canal)
    {
        Lecturas++;
        if (FallosPendientes > 0)
        {
            FallosPendientes--;
            throw new SensorException($"El dispositivo IIO no respondió al leer {canal}.");
        }
        if (!_canales.TryGetValue(canal, out var valor)) throw new SensorException($"Canal IIO inexistente: {canal}.");
        return valor();
    }
}

/// <summary>Salida digital falsa: recuerda su valor y el historial de cambios.</summary>
public sealed class SalidaSimulada : ISalidaDigital
{
    public int Pin { get; }
    public bool Valor { get; private set; }
    public List<bool> Historial { get; } = new();
    public bool Liberada { get; private set; }

    public SalidaSimulada(int pin = -1, bool valorInicial = false)
    {
        Pin = pin;
        Valor = valorInicial;
    }

    public void Escribir(bool alto)
    {
        if (Liberada) throw new ObjectDisposedException(nameof(SalidaSimulada));
        Valor = alto;
        Historial.Add(alto);
    }

    public void Dispose() => Liberada = true;
}
