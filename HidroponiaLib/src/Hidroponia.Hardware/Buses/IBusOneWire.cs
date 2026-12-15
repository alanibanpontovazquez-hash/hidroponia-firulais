namespace Hidroponia.Hardware.Buses;

/// <summary>Bus 1-Wire. Varios dispositivos comparten el mismo cable de datos y se
/// distinguen por su identificador único de 64 bits (por ejemplo "28-0123456789ab").</summary>
public interface IBusOneWire
{
    /// <summary>Identificadores de los dispositivos de una familia ("28" = DS18B20).</summary>
    IReadOnlyList<string> ListarDispositivos(string familia);

    /// <summary>Texto que entrega el dispositivo (formato w1_slave del kernel).</summary>
    string LeerDatos(string idDispositivo);
}
