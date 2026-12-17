# Sistema de Hidroponía Inteligente · Rack «firulais»

**Equipo 8 · Grupo 5301 · Tópicos Avanzados de Programación · TESE (Ingeniería en Sistemas Computacionales)**
Profesora: Alejandra González Sánchez

Rack hidropónico NFT de lechuga romana controlado por una **Raspberry Pi 4 Model B (2 GB)** con un **centro de control concurrente en C# (.NET 10)** y una **web de monitoreo del ciclo de vida** publicada en GitHub Pages.

- 🌐 **Monitoreo en la nube (celular, desde cualquier lugar):** https://alanibanpontovazquez-hash.github.io/hidroponia-firulais/
- 🗄️ **Base de datos en la web:** https://alanibanpontovazquez-hash.github.io/hidroponia-firulais/bd/
- 🧭 **Portal del rack (todo con botones):** http://10.42.0.1:8000 — elegir qué programa controla el rack, probar hardware, ver registros, reiniciar o apagar
- 📶 **Centro de control:** http://10.42.0.1:8080 · **Control del rack (lógica de la puerta automática):** http://10.42.0.1:8091 · **Puerta automática (simulación):** http://10.42.0.1:8090 · **Editor de figuras (computación gráfica):** http://10.42.0.1:8092
- 📊 Páginas locales que ya existían: http://10.42.0.1 (panel) y http://10.42.0.1:5001 (dashboard Flask)

## Arquitectura del centro de control

| Hilo | Clase | Qué hace | Recurso del que es dueño |
| --- | --- | --- | --- |
| 1 · sensores | `HiloSensores` | Lee DS18B20, DHT22, BH1750 y HW-038 + ADS1115 cada 3 s | Buses 1-Wire, IIO e I2C |
| 2 · reglas | `HiloReglas` | Compara con los umbrales, decide bomba y lámparas, enciende los semáforos | GPIO de salida (relevadores K1/K2 y 9 LEDs) |
| 3 · web | `HiloWeb` | Servidor HTTP del hotspot: estado en vivo y control manual con PIN | Puerto 8080 |
| 4 · sincronización | `HiloSincronizacion` | SQLite, `datos.json`, recarga de rangos y subida a GitHub | `~/hidroponia.db`, archivos y red |
| principal | `Program` | Vigilante: revisa los latidos y apaga todo si el motor de reglas muere | — |

```
 sensores ──Channel acotado (DropOldest)──▶ reglas ──Volatile.Write(EstadoSistema)──▶ web / sincronización
                                             ▲
 web ──ConcurrentQueue<Comando> (PIN) ───────┘          sincronización ──Volatile.Write(Configuracion)──▶ reglas
```

Cada recurso tiene **un solo hilo dueño**; los hilos se comunican con un canal acotado, fotografías inmutables y colas concurrentes, por eso no hay bloqueos que detengan la operación.

## Estructura del repositorio

| Carpeta | Contenido |
| --- | --- |
| `HidroponiaLib/` | Librería (dominio + hardware), panel anterior y las aplicaciones de `apps/` |
| `apps/Hidroponia.CentroControl` | Centro de control concurrente (4 hilos, PIN, SQLite, nube) · puerto 8080 |
| `apps/Hidroponia.Portal` | Portal web para manejar todo sin comandos · puerto 8000 |
| `apps/Hidroponia.ControlRack` | Control del rack con la lógica de la puerta automática (Eric) · puerto 8091 |
| `apps/PuertaAutomatica` | Simulación de puerta automática con 3 hilos · puerto 8090 |
| `apps/Hidroponia.Figuras` | Editor de figuras geométricas con bindeo de datos (computación gráfica) · puerto 8092 |
| `docs/` | Página de GitHub Pages (monitoreo del ciclo de vida) |
| `docs/bd/` | Página que lee la base SQLite en el navegador (sql.js): resumen, gráficas, tablas, plantas y consultas SQL |
| `basedatos/crear_bd.py` | Crea `hidroponia.db` con el catálogo del rack y 21 días de datos de ejemplo (simulados) |
| `instalador/` | `instalar_todo_portal.sh` (todo: portal, centro, control del rack y puerta), `instalar_centro.sh` y `seguridad.sh` |
| rama `datos` | `estado.json` y `ciclo_vida.json` que sube la Raspberry cada 5 min |

## Instalación en la Raspberry

```bash
git clone https://github.com/alanibanpontovazquez-hash/hidroponia-firulais.git
cd hidroponia-firulais
bash instalador/instalar_todo_portal.sh   # compila e instala todo; pide el PIN la primera vez
bash instalador/instalar_centro.sh        # opcional: guardar el token de GitHub para la nube
bash instalador/seguridad.sh              # opcional, pregunta cada paso
```

Sin escribir comandos: descarga el paquete de actualización y da doble clic a `INSTALAR_EN_RASPBERRY.bat` desde una laptop conectada al Wi-Fi firulais. Después todo se maneja en http://10.42.0.1:8000.

## Seguridad

- Ningún secreto está en este repositorio: el PIN (solo su hash SHA-256 con sal) y el token viven en `/etc/hidroponia/centro.env` (root, 600).
- El token de GitHub es **de acceso fino**, solo para este repositorio y solo con permiso *Contents*.
- La página de la nube **solo muestra datos**; el control de bomba y lámparas existe únicamente en la red local y pide PIN (bloqueo de 5 min tras 5 intentos fallidos, sesiones de 30 min).
- La bomba nunca enciende con nivel de agua bajo, ni siquiera en modo manual ni en las pruebas del portal.
- El portal solo puede usar `sudo` para iniciar/detener los servicios del rack, leer sus registros, reiniciar y apagar (`/etc/sudoers.d/hidroponia-portal`). Centro, panel y control del rack se excluyen entre sí con `Conflicts=` de systemd.
