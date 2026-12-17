"""Crea hidroponia.db: base SQLite del rack hidropónico «firulais» (Equipo 8).
Las tablas registros, eventos_centro y config tienen la MISMA estructura que usa el
centro de control en la Raspberry, así que la página también puede abrir la base real.
Los datos de ejemplo son SIMULADOS (21 días) y quedan marcados en la tabla config."""
import sqlite3, math, random, os, datetime as dt
random.seed(8)
RUTA = "hidroponia.db"
if os.path.exists(RUTA): os.remove(RUTA)
bd = sqlite3.connect(RUTA); c = bd.cursor()
c.executescript("""
PRAGMA foreign_keys = ON;
-- ===================== CATÁLOGOS =====================
CREATE TABLE sensores (
  id INTEGER PRIMARY KEY, clave TEXT UNIQUE NOT NULL, nombre TEXT NOT NULL, modelo TEXT NOT NULL,
  magnitud TEXT NOT NULL, unidad TEXT NOT NULL, conexion TEXT NOT NULL, proto TEXT,
  rango_min REAL, rango_max REAL, resolucion REAL);
CREATE TABLE actuadores (
  id INTEGER PRIMARY KEY, clave TEXT UNIQUE NOT NULL, nombre TEXT NOT NULL, relevador TEXT,
  gpio INTEGER, pin_fisico INTEGER, carga TEXT, voltaje TEXT);
CREATE TABLE umbrales (
  id INTEGER PRIMARY KEY, sensor_id INTEGER NOT NULL REFERENCES sensores(id),
  ideal_min REAL, ideal_max REAL, critico_min REAL, critico_max REAL, accion TEXT);
CREATE TABLE etapas (
  id INTEGER PRIMARY KEY, nombre TEXT UNIQUE NOT NULL, dia_inicio INTEGER NOT NULL, dia_fin INTEGER NOT NULL,
  horas_luz INTEGER, descripcion TEXT);
CREATE TABLE variedades (
  id INTEGER PRIMARY KEY, nombre TEXT UNIQUE NOT NULL, nombre_cientifico TEXT,
  dias_germinacion INTEGER, dias_cosecha INTEGER, ph_min REAL, ph_max REAL, temp_agua_ideal TEXT);
CREATE TABLE cultivos (
  id INTEGER PRIMARY KEY, variedad_id INTEGER NOT NULL REFERENCES variedades(id),
  nivel_rack INTEGER NOT NULL CHECK (nivel_rack BETWEEN 1 AND 3), posicion INTEGER NOT NULL CHECK (posicion BETWEEN 1 AND 5),
  fecha_siembra TEXT NOT NULL, fecha_trasplante TEXT, estado TEXT NOT NULL DEFAULT 'creciendo',
  UNIQUE (nivel_rack, posicion));
-- ===================== MISMAS TABLAS QUE LA RASPBERRY =====================
CREATE TABLE registros (
  id INTEGER PRIMARY KEY AUTOINCREMENT, fecha TEXT NOT NULL,
  temp_agua REAL, temp_aire REAL, humedad REAL, luz REAL,
  etapa TEXT, estado_general TEXT, led TEXT, bomba INTEGER, lamparas INTEGER, nivel_agua REAL);
CREATE INDEX idx_registros_fecha ON registros (fecha);
CREATE TABLE eventos_centro (
  id INTEGER PRIMARY KEY AUTOINCREMENT, fecha TEXT NOT NULL, tipo TEXT NOT NULL, detalle TEXT);
CREATE INDEX idx_eventos_centro_fecha ON eventos_centro (fecha);
CREATE TABLE config (clave TEXT PRIMARY KEY, valor TEXT);
-- ===================== VISTAS =====================
CREATE VIEW v_resumen_diario AS
  SELECT substr(fecha,1,10) AS dia, COUNT(*) AS lecturas,
         ROUND(AVG(temp_agua),1) AS agua_prom, ROUND(MIN(temp_agua),1) AS agua_min, ROUND(MAX(temp_agua),1) AS agua_max,
         ROUND(AVG(temp_aire),1) AS aire_prom, ROUND(AVG(humedad),0) AS humedad_prom,
         ROUND(MAX(luz),0) AS luz_max, ROUND(MIN(nivel_agua),0) AS nivel_min,
         SUM(estado_general = 'critico') AS lecturas_criticas
  FROM registros GROUP BY dia ORDER BY dia;
CREATE VIEW v_estado_actual AS
  SELECT * FROM registros ORDER BY fecha DESC LIMIT 1;
CREATE VIEW v_cultivos AS
  SELECT c.id, v.nombre AS variedad, c.nivel_rack, c.posicion, c.fecha_siembra, c.fecha_trasplante, c.estado,
         CAST(julianday((SELECT MAX(fecha) FROM registros)) - julianday(c.fecha_siembra) AS INTEGER) AS dias,
         (SELECT e.nombre FROM etapas e WHERE CAST(julianday((SELECT MAX(fecha) FROM registros)) - julianday(c.fecha_siembra) AS INTEGER)
                 BETWEEN e.dia_inicio AND e.dia_fin) AS etapa
  FROM cultivos c JOIN variedades v ON v.id = c.variedad_id;
CREATE VIEW v_sensores_umbrales AS
  SELECT s.nombre, s.modelo, s.unidad, s.conexion, u.ideal_min, u.ideal_max, u.critico_min, u.critico_max, u.accion
  FROM sensores s LEFT JOIN umbrales u ON u.sensor_id = s.id;
""")
sens = [
 (1,"temp_agua","Temperatura del agua","DS18B20 (sonda)","temperatura","°C","1-Wire · GPIO4 (pin 7) · 4.7 kΩ a 3.3 V","Proto 2 · Agua",-55,125,0.0625),
 (2,"temp_aire","Temperatura del aire","DHT11 (módulo azul)","temperatura","°C","GPIO23 (pin 16) · driver dht11","Proto 3 · Aire",0,50,1),
 (3,"humedad","Humedad relativa","DHT11 (módulo azul)","humedad","%","GPIO23 (pin 16) · driver dht11","Proto 3 · Aire",20,90,1),
 (4,"luz","Luz","BH1750","iluminancia","lx","I2C 0x23 · SDA pin 3 / SCL pin 5","Proto 1 · Luz",1,65535,1),
 (5,"nivel_agua","Nivel del tanque","HW-038 + ADS1115","nivel","%","I2C 0x48 (A0) · alimentación GPIO24 (pin 18)","Proto 1 · Luz",0,100,1)]
c.executemany("INSERT INTO sensores VALUES (?,?,?,?,?,?,?,?,?,?,?)", sens)
c.executemany("INSERT INTO actuadores VALUES (?,?,?,?,?,?,?,?)", [
 (1,"bomba","Bomba sumergible Aqua Sub 4215","K1",5,29,"25 W · 1500 L/h","127 V CA"),
 (2,"lamparas","Tira LED de cultivo","K2",6,31,"tira LED","12 V CD"),
 (3,"sem_agua","Semáforo AGUA (rojo/amarillo/verde)",None,17,11,"LEDs con 220 Ω (GPIO17/27/22)","3.3 V"),
 (4,"sem_luz","Semáforo LUZ (rojo/amarillo/verde)",None,16,36,"LEDs con 220 Ω (GPIO16/20/21)","3.3 V"),
 (5,"sem_aire","Semáforo AIRE (rojo/amarillo/verde)",None,13,33,"LEDs con 220 Ω (GPIO13/19/26)","3.3 V")])
c.executemany("INSERT INTO umbrales (sensor_id,ideal_min,ideal_max,critico_min,critico_max,accion) VALUES (?,?,?,?,?,?)", [
 (1,18,24,15,27,"Semáforo AGUA; alerta si sale del rango"),
 (2,18,26,12,32,"Semáforo AIRE; ventilación arriba de 26 °C"),
 (3,50,80,35,90,"Semáforo AIRE; ventilación arriba de 85 %"),
 (4,8000,20000,None,None,"Lámparas si hay menos de 8 000 lx en el fotoperiodo"),
 (5,40,100,20,None,"Bomba bloqueada si el nivel baja del 20 %")])
c.executemany("INSERT INTO etapas VALUES (?,?,?,?,?,?)", [
 (1,"germinación",0,7,0,"Semilla en esponja, sin luz directa"),
 (2,"plántula",8,20,14,"Primeras hojas verdaderas; pasa al rack"),
 (3,"crecimiento",21,45,16,"Crecimiento vegetativo en el canal NFT"),
 (4,"cosecha",46,60,16,"Lista para cosechar")])
c.execute("INSERT INTO variedades VALUES (1,'Lechuga orejona (romana)','Lactuca sativa var. longifolia',7,50,5.5,6.5,'18–22 °C')")
inicio = dt.datetime(2026,11,26,0,0)
cult=[]
for n in (1,2,3):
    for p in range(1,6):
        siembra = dt.date(2026,11,10) + dt.timedelta(days=(n-1)*3 + (p%2))
        cult.append((1,n,p,siembra.isoformat(),(siembra+dt.timedelta(days=14)).isoformat(),"creciendo"))
cult[7] = cult[7][:5]+("replantada",)
c.executemany("INSERT INTO cultivos (variedad_id,nivel_rack,posicion,fecha_siembra,fecha_trasplante,estado) VALUES (?,?,?,?,?,?)", cult)

# ===================== REGISTROS SIMULADOS (cada 15 min, 21 días) =====================
def clasif(v, lo, hi, clo, chi):
    if v is None: return "sin_dato"
    if (clo is not None and v < clo) or (chi is not None and v > chi): return "critico"
    if v < lo or v > hi: return "precaucion"
    return "ideal"
nivel = 92.0; filas=[]; eventos=[]
t = inicio; fin = inicio + dt.timedelta(days=21)
lamp_prev = None; crit_prev = None
while t < fin:
    h = t.hour + t.minute/60; d = (t - inicio).days
    calor = 2.5 if 10 <= d <= 12 else 0           # ola de calor simulada (días 11–13)
    aire = 20 + 4*math.sin((h-9)/24*2*math.pi) + calor + random.gauss(0,0.4)
    agua = 19.5 + 1.6*math.sin((h-11)/24*2*math.pi) + calor*0.6 + random.gauss(0,0.08)
    hum = max(30, min(90, 68 - (aire-20)*3 + random.gauss(0,2)))
    nublado = d in (4,5,15)
    sol = max(0.0, math.sin((h-6.5)/13*math.pi)) if 6.5 <= h <= 19.5 else 0.0
    luz = sol*(9000 if nublado else 26000)*random.uniform(0.9,1.05)
    regando = (t.minute < 15)                      # riego NFT: 15 min cada hora
    nivel -= 0.06 if regando else 0.01             # evaporación y consumo
    if d == 9 and h >= 14: nivel = min(nivel, 17 + random.uniform(-0.5,0.5))   # fuga simulada
    if nivel < 12 or (d == 10 and t.hour == 9 and t.minute == 0): nivel = 95.0; eventos.append((t,"tanque","Tanque rellenado a 95 %"))
    bloqueada = nivel < 20
    bomba = int(regando and not bloqueada)
    lamparas = int(6 <= h < 22 and luz < 8000)
    estados = [clasif(round(agua,1),18,24,15,27), clasif(round(aire),18,26,12,32), clasif(round(hum),50,80,35,90), clasif(nivel,40,100,20,None)]
    general = "critico" if "critico" in estados else "precaucion" if "precaucion" in estados else "ideal"
    led = {"ideal":"verde","precaucion":"amarillo","critico":"rojo"}[general]
    dia_cultivo = (t.date() - dt.date(2026,11,10)).days
    etapa = "plántula" if dia_cultivo <= 20 else "crecimiento" if dia_cultivo <= 45 else "cosecha"
    filas.append((t.strftime("%Y-%m-%d %H:%M:%S"), round(agua,2), float(round(aire)), float(round(hum)), round(luz,0),
                  etapa, general, led, bomba, lamparas, round(nivel,1)))
    if lamparas != lamp_prev: eventos.append((t,"lamparas","Lámparas " + ("encendidas (poca luz en el fotoperiodo)" if lamparas else "apagadas")))
    if bloqueada and crit_prev is not True: eventos.append((t,"seguridad",f"Nivel {nivel:.0f} % bajo el mínimo: bomba bloqueada"))
    if not bloqueada and crit_prev is True: eventos.append((t,"seguridad",f"Nivel recuperado ({nivel:.0f} %): bomba desbloqueada"))
    if round(aire) > 26 and (not eventos or eventos[-1][1] != "aire" or (t-eventos[-1][0]).seconds > 3*3600):
        eventos.append((t,"aire",f"Aire a {round(aire)} °C: semáforo AIRE en rojo"))
    lamp_prev = lamparas; crit_prev = bloqueada
    t += dt.timedelta(minutes=15)
c.executemany("INSERT INTO registros (fecha,temp_agua,temp_aire,humedad,luz,etapa,estado_general,led,bomba,lamparas,nivel_agua) VALUES (?,?,?,?,?,?,?,?,?,?,?)", filas)
eventos.insert(0,(inicio,"sistema","Centro de control iniciado (4 hilos)"))
c.executemany("INSERT INTO eventos_centro (fecha,tipo,detalle) VALUES (?,?,?)", [(e[0].strftime("%Y-%m-%d %H:%M:%S"),e[1],e[2]) for e in sorted(eventos)])
c.executemany("INSERT INTO config VALUES (?,?)", [
 ("datos","SIMULADOS: registros de ejemplo de 21 días generados por crear_bd.py (no son lecturas reales)"),
 ("equipo","Equipo 8 · TESE · Tópicos Avanzados de Programación"),
 ("rack","firulais · Raspberry Pi 4 · 3 niveles NFT × 5 plantas"),
 ("intervalo_minutos","15"),("riego","15 min cada hora"),("fotoperiodo","06:00–22:00"),
 ("version_bd","1")])
bd.commit()
for tb in ("sensores","actuadores","umbrales","etapas","variedades","cultivos","registros","eventos_centro","config"):
    print(tb, c.execute(f"SELECT COUNT(*) FROM {tb}").fetchone()[0])
print(c.execute("SELECT * FROM v_resumen_diario LIMIT 3").fetchall())
print(c.execute("SELECT variedad,nivel_rack,posicion,dias,etapa FROM v_cultivos LIMIT 3").fetchall())
print(c.execute("PRAGMA integrity_check").fetchone(), c.execute("PRAGMA foreign_key_check").fetchall())
bd.execute("VACUUM"); bd.close(); print(os.path.getsize(RUTA)//1024, "KB")
