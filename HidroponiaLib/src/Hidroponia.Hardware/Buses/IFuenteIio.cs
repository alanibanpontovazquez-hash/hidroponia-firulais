namespace Hidroponia.Hardware.Buses;

/// <summary>Canales de un dispositivo IIO (Industrial I/O) del kernel de Linux.</summary>
public interface IFuenteIio
{
    bool Disponible { get; }

    /// <summary>Lee un canal, por ejemplo "in_temp_input". Lanza
    /// <see cref="SensorException"/> si el dispositivo no respondió.</summary>
    string Leer(string canal);
}
