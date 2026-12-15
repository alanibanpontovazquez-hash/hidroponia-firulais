# Librería Hidroponia: diseño y fundamentación

Equipo 8 · Tópicos Avanzados de Programación · TESE

## 1. Objetivo

Crear una librería propia y reutilizable en C# (.NET 10) que separe el **hardware** del sistema de hidroponía (sensores, relevadores y LEDs) de las **reglas del cultivo** (qué necesita la planta en cada etapa). El controlador del rack se arma combinando piezas pequeñas, cada una con una sola responsabilidad. Así se puede cambiar o agregar un componente sin modificar los demás.

## 2. Arquitectura

La solución tiene dos librerías y dos programas que las usan:

| Proyecto | Tipo | Contenido | Depende de |
|---|---|---|---|
| `Hidroponia.Dominio` | Librería | `Planta`, `Cultivo`, `EtapaCrecimiento`, `Umbral`, `Rango`, `Medicion`, `CatalogoPlantas` | Nada |
| `Hidroponia.Hardware` | Librería | Drivers DS18B20, DHT22 y BH1750; relevadores GPIO y PCF8574; semáforo de LEDs; buses; simuladores | Dominio, `System.Device.Gpio` |
| `Hidroponia.Demo` | Consola | Controlador de ejemplo del rack | Ambas librerías |
| `Hidroponia.Pruebas` | Consola | 34 pruebas automáticas con hardware simulado | Ambas librerías |

```mermaid
flowchart TB
    subgraph App["Aplicación (Demo / SensoresWeb)"]
        C[Controlador del rack]
    end
    subgraph Dom["Hidroponia.Dominio (sin hardware)"]
        P[Planta] --> E[EtapaCrecimiento] --> U[Umbral]
        CU[Cultivo] --> P
        M[Medicion]
    end
    subgraph Hw["Hidroponia.Hardware"]
        IS[ISensor] --- DS[Ds18b20]
        IS --- DH[Dht22]
        IS --- BH[Bh1750]
        IR[IRelevador] --- RG[RelevadorGpio]
        IR --- RP[Canal PCF8574]
        SEM[IndicadorSemaforo]
        subgraph Buses["Capa de buses"]
            OW[IBusOneWire]
            I2[IDispositivoI2c]
            IO[IFuenteIio]
            SD[ISalidaDigital]
        end
        DS --> OW
        BH --> I2
        RP --> I2
        DH --> IO
        RG --> SD
        SEM --> SD
    end
    C --> IS
    C --> IR
    C --> SEM
    C --> CU
    IS -- produce --> M
    CU -- evalúa --> M
```

**Regla de dependencias:** el dominio no sabe que existe una Raspberry, así que se puede probar en cualquier computadora. Los sensores tampoco hablan con el sistema operativo directamente: lo hacen a través de una interfaz de bus. El único tipo que comparten ambas librerías es `Medicion`, que es el idioma común entre lo que se mide y lo que se evalúa.

## 3. Descomposición del hardware en componentes

Cada componente físico se dividió en dos capas:

1. **Bus:** cómo se transmiten los bits (1-Wire, I2C, GPIO o IIO del kernel).
2. **Driver:** qué significan esos bits para ese chip en particular (comandos, conversión a unidades, validaciones).

| Componente físico | Bus (interfaz) | Implementación real | Driver | Magnitudes |
|---|---|---|---|---|
| DS18B20 | `IBusOneWire` | `OneWireSysfs` (driver w1 del kernel) | `Ds18b20` | Temperatura del agua |
| DHT22 | `IFuenteIio` | `IioSysfs` (driver dht11 del kernel) | `Dht22` | Temperatura y humedad del aire |
| BH1750 | `IDispositivoI2c` | `DispositivoI2cLinux` | `Bh1750` | Luminosidad |
| Relevador | `ISalidaDigital` | `SalidaGpio` | `RelevadorGpio` | — |
| Módulo de 8 relevadores | `IDispositivoI2c` | `DispositivoI2cLinux` | `ModuloRelevadoresPcf8574` | — |
| 3 LEDs | `ISalidaDigital` | `SalidaGpio` | `IndicadorSemaforo` | — |

`PlacaRaspberry` es la fábrica del hardware real: abre un solo `GpioController`, entrega los buses y al terminar libera todo en orden, dejando los relevadores apagados.

### Encapsulamiento

- **Los detalles del chip quedan dentro del driver.** Los comandos `0x01` y `0x10` del BH1750, la división entre 1.2, el formato `t=21375` del DS18B20 o el valor falso de 85 °C no salen de su clase. Quien usa la librería solo llama `Leer()` y recibe mediciones en °C, % o lx.
- **Un solo tipo de error.** Cada driver convierte los errores del sistema (`IOException`, permisos, CRC inválido) en `SensorException` con un mensaje en español que dice qué revisar. `IntentarLeer()` permite que un sensor desconectado no detenga a los demás.
- **Estado seguro por defecto.** Los relevadores se crean apagados y `Dispose()` los apaga. Así, si el programa termina, la bomba no se queda encendida.
- **Validación en el constructor.** Un `Umbral` cuyo rango ideal no cabe en el tolerable, una `Planta` con etapas que no son continuas o un `Cultivo` sin plantas no se pueden crear. Los errores de configuración aparecen al arrancar y no a media cosecha.

## 4. Fundamentación de la selección de componentes

| Necesidad | Seleccionado | Alternativas consideradas | Por qué |
|---|---|---|---|
| Temperatura del **agua** | **DS18B20** sumergible | NTC + MCP3008, LM35 | Es digital, así que no necesita convertidor analógico. Viene sellado en acero inoxidable, tiene precisión de ±0.5 °C sin calibrar y se pueden conectar varios en un solo pin. El equipo probó primero la sonda NTC de un termómetro comercial: exigía desoldarla, sellarla, agregar un MCP3008 y calibrarla. |
| Temperatura y humedad del **aire** | **DHT22** | DHT11, BME280 | El DHT11 solo mide de 20 a 80 % de humedad con ±5 % y resolución de 1 °C, lo que no alcanza para la germinación (70–90 %). El BME280 es más preciso pero más caro, y su presión atmosférica no se usa. El DHT22 cubre de 0 a 100 % con ±2–5 %. |
| **Luz** | **BH1750** | LDR (fotorresistencia) + MCP3008 | Entrega los **lux** ya calculados por I2C. Una LDR solo da un valor relativo que cambia de pieza a pieza y necesita convertidor analógico. |
| **Actuadores** (bomba y lámparas) | Módulo de relevadores con optoacoplador | Transistor MOSFET | El relevador aísla la Raspberry de la carga y permite manejar la bomba y las lámparas de 127 V CA. El módulo PCF8574 permite crecer a 8 relevadores sin gastar más pines. |
| **Indicador local** | 3 LEDs con 330 Ω | Pantalla LCD | Es barato, se entiende de un vistazo y reutiliza la misma clase de salida que los relevadores. |

### Fundamentación de los buses

- **1-Wire para el DS18B20:** se usa el driver w1 que ya trae el kernel, que resuelve los tiempos del protocolo. Leer `/sys/bus/w1/devices` es confiable y no bloquea pines.
- **I2C para el BH1750 y el PCF8574:** dos cables (SDA y SCL) para muchos dispositivos, cada uno con su dirección (0x23 el BH1750 y 0x20 el PCF8574).
- **IIO del kernel para el DHT22:** el DHT22 transmite bits que duran 26 o 70 µs. Un programa .NET en Linux no puede garantizar esos tiempos, porque el sistema puede pausar el proceso en cualquier momento y las lecturas fallarían seguido. El driver `dht11` del kernel, que también maneja el DHT22, mide los tiempos con interrupciones. Nuestro driver le agrega validación de rangos, reintentos y el respeto al intervalo mínimo de 2 s entre consultas.
- **GPIO para relevadores y LEDs:** basta un pin digital por salida.

### Mapa de pines (sin conflictos)

| Componente | GPIO (BCM) | Pin físico |
|---|---|---|
| LED rojo / amarillo / verde | 17 / 27 / 22 | 11 / 13 / 15 |
| DS18B20 (1-Wire) | 4 | 7 |
| BH1750 y PCF8574 (I2C SDA / SCL) | 2 / 3 | 3 / 5 |
| DHT22 | 23 | 16 |
| Relevador de la bomba / lámparas | 5 / 6 | 29 / 31 |
| 3.3 V / 5 V (módulo de relevadores) / GND | — | 1 / 2 / 9 |

## 5. Modelos Planta y Cultivo

- **`Planta`** es el *perfil de la especie*. Contiene sus etapas de crecimiento, la ventana de cosecha y, en cada etapa, los umbrales de cada magnitud y las horas de luz. Es un molde que se reutiliza en todas las siembras de esa especie.
- **`Cultivo`** es *una siembra concreta*: qué planta, cuándo, cuántas y dónde. Calcula:
  - los **días desde la siembra** y la **etapa actual**,
  - la **maduración** (porcentaje y estado: en crecimiento, lista para cosechar o cosecha atrasada) y la **ventana de cosecha**,
  - la **evaluación** de las mediciones contra los umbrales de *esa etapa*. El estado general es el peor de todas las variables, y la luz no se evalúa durante la noche.
- **`Umbral`** define dos rangos, **ideal** (verde) y **tolerable** (amarillo). Todo lo que queda fuera es **crítico** (rojo). Es la misma regla que usa el semáforo de LEDs.

Ejemplo (lechuga romana, días contados desde la siembra; valores de referencia del proyecto):

| Etapa | Días | Agua (°C) ideal / tolerable | Humedad (%) ideal / tolerable | Luz (lx) ideal | Horas de luz |
|---|---|---|---|---|---|
| Germinación | 0–5 | 18–22 / 15–25 | 70–90 / 60–95 | 1 000–6 000 | 12 |
| Plántula | 6–14 | 18–22 / 15–25 | 60–75 / 50–85 | 5 000–15 000 | 16 |
| Crecimiento vegetativo | 15–29 | 18–22 / 15–25 | 50–70 / 40–80 | 10 000–25 000 | 14 |
| Cosecha | 30–40 | 18–22 / 15–25 | 50–70 / 40–80 | 10 000–25 000 | 14 |

## 6. Reutilización

1. **Varios sensores iguales sin código nuevo.** `Ds18b20.Detectar(bus)` crea un objeto por cada sonda conectada al mismo cable, por ejemplo una por nivel del rack.
2. **Polimorfismo.** El controlador recorre una `List<ISensor>` y una lista de `IRelevador`. Un relevador por GPIO y uno del módulo I2C se usan exactamente igual (hay una prueba que lo demuestra).
3. **Agregar un sensor nuevo**, por ejemplo uno de pH, consiste en crear una clase que implemente `ISensor`. No se modifica ninguna clase existente (principio abierto/cerrado).
4. **Agregar una especie nueva** no requiere programar: se describe con los mismos modelos. `CatalogoPlantas.Albahaca` usa las mismas clases que la lechuga, con otros umbrales.
5. **El mismo `ISalidaDigital`** sirve para relevadores y LEDs, y el mismo `IDispositivoI2c` para el BH1750 y el PCF8574.
6. **Hardware simulado.** `OneWireSimulado`, `I2cSimulado`, `IioSimulado` y `SalidaSimulada` implementan las mismas interfaces que los buses reales. Por eso las pruebas y la demo (`--simulado`) corren en cualquier computadora.
7. **Empaquetado.** Cada librería es un paquete NuGet independiente (`dotnet pack`), y otro proyecto puede usar solo `Hidroponia.Dominio` sin cargar los drivers.

### Principios aplicados

| Principio | Dónde |
|---|---|
| Responsabilidad única | El bus transmite, el driver interpreta, el dominio decide y el controlador orquesta |
| Abierto/cerrado | Sensores, relevadores y plantas nuevas se agregan sin editar las clases existentes |
| Sustitución de Liskov | Cualquier `ISensor`, `IRelevador` o bus simulado sustituye al real |
| Segregación de interfaces | Interfaces pequeñas: `ISalidaDigital` tiene solo `Escribir` y `Valor` |
| Inversión de dependencias | Los drivers reciben la interfaz del bus en el constructor, no crean el hardware |

## 7. Verificación

`dotnet run --project tests/Hidroponia.Pruebas` ejecuta 34 pruebas sin hardware. Cubren:

- **Interpretación de datos:** el formato del DS18B20 (temperaturas negativas, CRC inválido, el valor falso de 85 °C), la conversión de lux y los comandos de arranque del BH1750.
- **Robustez del DHT22:** reintentos, el intervalo de 2 s y el rechazo de valores imposibles.
- **Actuadores:** la lógica activo en bajo de los relevadores, el byte que se envía al PCF8574 y el semáforo.
- **Dominio:** las etapas, la maduración, la evaluación y la validación de los modelos.

En la Raspberry, `dotnet run --project apps/Hidroponia.Demo` ejecuta el ciclo con el hardware real.
