namespace Hidroponia.Hardware.Placa;

/// <summary>Mapa de pines del proyecto (numeración BCM). El número físico va en el comentario.
/// Ningún pin se repite, así todos los componentes pueden conectarse a la vez.</summary>
public static class PinesHidroponia
{
    // Semáforo del AGUA (DS18B20 + nivel de agua: muestra la peor)
    public const int LedRojo = 17;          // pin 11
    public const int LedAmarillo = 27;      // pin 13
    public const int LedVerde = 22;         // pin 15
    // Semáforo de la LUZ (BH1750)
    public const int LuzRojo = 16;          // pin 36
    public const int LuzAmarillo = 20;      // pin 38
    public const int LuzVerde = 21;         // pin 40
    // Semáforo del AIRE (DHT22: temperatura y humedad, muestra la peor)
    public const int AireRojo = 13;         // pin 33
    public const int AireAmarillo = 19;     // pin 35
    public const int AireVerde = 26;        // pin 37
    public const int OneWire = 4;           // pin 7   DS18B20
    public const int I2cSda = 2;            // pin 3   BH1750 (0x23) y ADS1115 (0x48)
    public const int I2cScl = 3;            // pin 5
    public const int Dht22 = 23;            // pin 16  (dtoverlay=dht11,gpiopin=23)
    public const int NivelVcc = 24;         // pin 18  alimenta el HW-038 solo al medir
    public const int RelevadorBomba = 5;    // pin 29
    public const int RelevadorLamparas = 6; // pin 31
    public const int BusI2c = 1;
}
