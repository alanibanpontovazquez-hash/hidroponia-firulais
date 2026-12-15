# Hidroponia: librería de drivers y modelos

Librería en C# (.NET 10) para el rack de hidroponía en Raspberry Pi 4. Incluye drivers propios para **DS18B20**, **DHT22** y **BH1750**, relevadores por **GPIO** e **I2C (PCF8574)**, un semáforo de LEDs y los modelos **Planta** y **Cultivo**. El diseño y su justificación están en [DISENO.md](DISENO.md).

```
HidroponiaLib/
├── src/Hidroponia.Dominio/     Planta, Cultivo, etapas, umbrales (sin hardware)
├── src/Hidroponia.Hardware/    Buses, sensores, relevadores, semáforo, simuladores
├── apps/Hidroponia.Demo/       Controlador de ejemplo del rack (solo terminal)
├── apps/Hidroponia.Panel/      Panel en tiempo real: sensores + LEDs + relevadores + SQLite + página web
├── web/index.html              Página del panel (va en /var/www/html/)
├── scripts/probar_hardware.sh  Prueba cada componente sin .NET
└── tests/Hidroponia.Pruebas/   34 pruebas con hardware simulado
```

## 1. Probar sin Raspberry

Funciona en cualquier computadora con el SDK de .NET 10:

```
dotnet run --project tests/Hidroponia.Pruebas
dotnet run --project apps/Hidroponia.Demo -- --simulado
```

## 2. Preparar la Raspberry (una sola vez)

```
sudo raspi-config nonint do_onewire 0     # DS18B20 en GPIO4
sudo raspi-config nonint do_i2c 0         # BH1750 / PCF8574
echo "dtoverlay=dht11,gpiopin=23" | sudo tee -a /boot/firmware/config.txt   # DHT22
sudo apt install -y i2c-tools
sudo reboot
```

Comprobar después de reiniciar:

```
ls /sys/bus/w1/devices/          # debe aparecer 28-xxxxxxxxxxxx (DS18B20)
i2cdetect -y 1                   # debe aparecer 23 (BH1750) y 20 si hay PCF8574
ls /sys/bus/iio/devices/         # debe aparecer iio:device0 (DHT22)
```

## 3. Conexiones

| Componente | Conexión |
|---|---|
| DS18B20 | Rojo → 3.3 V (pin 1), negro → GND, amarillo → GPIO4 (pin 7), 4.7 kΩ entre amarillo y 3.3 V |
| DHT22 | VCC → 3.3 V, GND → GND, DATA → GPIO23 (pin 16), 10 kΩ a 3.3 V (los módulos de 3 pines ya la traen) |
| BH1750 | VCC → 3.3 V, GND → GND, SDA → pin 3, SCL → pin 5, ADDR → GND (0x23) |
| Relevadores | VCC → 5 V (pin 2), GND → GND, IN1 (bomba) → GPIO5 (pin 29), IN2 (lámparas) → GPIO6 (pin 31) |
| Bomba Aqua Sub 4215 (127 V CA, 25 W) | Fase de la clavija → fusible de 1 A → COM de K1; NO de K1 → bomba; neutro directo a la bomba |
| Lámparas (tira LED 12 V) | + de la fuente de 12 V → COM de K2; NO de K2 → + de la tira; – de la fuente → – de la tira |
| LEDs | Rojo GPIO17 (pin 11), amarillo GPIO27 (pin 13), verde GPIO22 (pin 15), cada uno con 330 Ω |

⚠ **Seguridad:** conecta todo con la Raspberry apagada. Los sensores van a **3.3 V**, nunca a 5 V. La bomba funciona con **127 V CA**: el relevador debe estar marcado para 10 A 250 VAC y cortar la **fase**; todo el cableado de 127 V va dentro de una caja cerrada, con fusible, lejos de la protoboard y del agua, y debe revisarlo una persona con experiencia en instalaciones eléctricas antes de enchufarlo. Nunca lo toques mientras esté enchufado. Diagrama completo: [docs/diagrama_conexiones_completo.png](docs/diagrama_conexiones_completo.png).

## 4. Ejecutar en la Raspberry

Copiar la carpeta a la Raspberry y ejecutar. La primera vez necesita internet para descargar `System.Device.Gpio`:

```
scp -r HidroponiaLib alan@10.42.0.1:~/proyectos/
ssh alan@10.42.0.1
cd ~/proyectos/HidroponiaLib
dotnet run --project tests/Hidroponia.Pruebas
dotnet run --project apps/Hidroponia.Demo
```

## 5. Uso en otro proyecto (por ejemplo SensoresWeb)

```
dotnet add reference ../HidroponiaLib/src/Hidroponia.Hardware/Hidroponia.Hardware.csproj
```

```csharp
using Hidroponia.Dominio;
using Hidroponia.Hardware.Placa;
using Hidroponia.Hardware.Sensores;

using var placa = new PlacaRaspberry();
var sondas = Ds18b20.Detectar(placa.OneWire());
var semaforo = placa.Semaforo();
var cultivo = new Cultivo("rack-1", CatalogoPlantas.LechugaRomana, new DateOnly(2026, 9, 19), 12);

var hoy = DateOnly.FromDateTime(DateTime.Now);
var evaluacion = cultivo.Evaluar(sondas[0].Leer(), hoy);
semaforo.Mostrar(evaluacion.EstadoGeneral);   // verde, amarillo o rojo
```

Para generar los paquetes NuGet: `dotnet pack -c Release -o paquetes`.

## 6. Panel en tiempo real (página web)

```
sudo cp ~/proyectos/HidroponiaLib/web/index.html /var/www/html/index.html
sudo mkdir -p /var/www/html/api && sudo chown alan:alan /var/www/html/api
cd ~/proyectos/HidroponiaLib
dotnet run --project apps/Hidroponia.Panel -- --siembra 2026-11-01
```

Abrir `http://10.42.0.1` en cualquier dispositivo conectado a la red **firulais**. La página se actualiza cada 3 s;
las lecturas se guardan cada 30 s en la tabla `registros` de `~/hidroponia.db`. La primera compilación necesita
internet en la Raspberry (cable Ethernet) para descargar `System.Device.Gpio` y `Microsoft.Data.Sqlite`.
