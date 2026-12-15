#!/bin/bash
# =====================================================================
#  ACTUALIZACIÓN COMPLETA DEL RACK «firulais» · Equipo 8
#  Lo ejecuta INSTALAR_EN_RASPBERRY.bat desde la laptop (no hace falta escribir comandos).
#  Instala o actualiza:
#    · Portal del rack            http://10.42.0.1:8000   (manejo de todo con botones)
#    · Centro de control          http://10.42.0.1:8080   (4 hilos, PIN, SQLite, nube)
#    · Control del rack (Eric)    http://10.42.0.1:8091   (lógica de la puerta automática)
#    · Puerta automática          http://10.42.0.1:8090   (simulación)
#    · Editor de figuras          http://10.42.0.1:8092   (computación gráfica)
#  Los secretos (PIN y token) solo viven en /etc/hidroponia/centro.env (root, 600).
# =====================================================================
set -u
D="$(cd "$(dirname "$0")" && pwd)"
L="$D/HidroponiaLib"; [ -d "$L" ] || L="$D/../HidroponiaLib"
ENV=/etc/hidroponia/centro.env
YO="$USER"
export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
V='\033[1;32m'; A='\033[1;33m'; R='\033[1;31m'; N='\033[0m'
paso() { echo; echo -e "${V}== $1 ==${N}"; }
ok()   { echo -e "   ${V}✓${N} $1"; }
ojo()  { echo -e "   ${A}!${N} $1"; }
mal()  { echo -e "   ${R}✗${N} $1"; }

echo -e "${V}"
echo "  ┌──────────────────────────────────────────────────────┐"
echo "  │  Actualización completa del rack «firulais» · Eq. 8  │"
echo "  └──────────────────────────────────────────────────────┘"
echo -e "${N}"

# ---------------------------------------------------------------- 1
paso "1/7 Revisando la Raspberry"
DOTNET="$HOME/.dotnet/dotnet"
[ -x "$DOTNET" ] || DOTNET="$(command -v dotnet || true)"
if [ -z "$DOTNET" ]; then
    mal "No encuentro .NET. Instálalo una vez con:  curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0"
    exit 1
fi
SDK=$("$DOTNET" --list-sdks | tail -1 | cut -d. -f1)
if [ -z "$SDK" ]; then mal "Hay runtime de .NET pero no SDK"; exit 1; fi
TF=""; [ "$SDK" -lt 10 ] && TF="-p:TargetFramework=net$SDK.0"
ok ".NET SDK $("$DOTNET" --list-sdks | tail -1 | cut -d' ' -f1)${TF:+ (se compila para net$SDK.0)}"
if getent hosts api.nuget.org >/dev/null 2>&1; then
    SIN_RED=0; ok "Con internet"
else
    SIN_RED=1; ojo "Sin internet: se compila con los paquetes que ya están guardados en la Raspberry"
    for pq in system.device.gpio/3.2.0 microsoft.data.sqlite/9.0.0; do
        if [ -d "$HOME/.nuget/packages/$pq" ]; then ok "Paquete guardado: ${pq%/*} ${pq#*/}"
        else ojo "Falta el paquete ${pq%/*} ${pq#*/} (lo que lo use no compilará sin internet)"; fi
    done
fi
sudo -v || { mal "Se necesita la contraseña de $YO para instalar"; exit 1; }
ok "Permisos de administrador"

# ---------------------------------------------------------------- 2
paso "2/7 PIN del operador"
sudo mkdir -p /etc/hidroponia && sudo chmod 700 /etc/hidroponia
if sudo test -f "$ENV" && sudo grep -q '^CENTRO_PIN_SHA256=.\+:' "$ENV"; then
    ok "Ya hay un PIN guardado (se usa el mismo en el portal, el centro y el control del rack)"
else
    echo "   Crea el PIN que pedirán las páginas para mover bomba, lámparas y servicios."
    while true; do
        read -r -s -p "   PIN (4 a 8 dígitos): " PIN; echo
        read -r -s -p "   Repite el PIN: " PIN2; echo
        [[ "$PIN" =~ ^[0-9]{4,8}$ ]] && [ "$PIN" = "$PIN2" ] && break
        ojo "Debe tener de 4 a 8 dígitos y coincidir. Otra vez."
    done
    SAL=$(head -c 12 /dev/urandom | od -An -tx1 | tr -d ' \n')
    HASH=$(printf '%s%s' "$SAL" "$PIN" | sha256sum | cut -d' ' -f1)
    unset PIN PIN2
    if sudo test -f "$ENV"; then
        sudo sed -i '/^CENTRO_PIN_SHA256=/d' "$ENV"
        echo "CENTRO_PIN_SHA256=$SAL:$HASH" | sudo tee -a "$ENV" >/dev/null
    else
        sudo tee "$ENV" >/dev/null <<ENVF
# Rack firulais · secretos (root, 600). No copiar a ningún repositorio.
CENTRO_PIN_SHA256=$SAL:$HASH
GITHUB_REPO=alanibanpontovazquez-hash/hidroponia-firulais
GITHUB_RAMA=datos
GITHUB_TOKEN=
NUBE_MINUTOS=5
ENVF
    fi
    sudo chown root:root "$ENV"; sudo chmod 600 "$ENV"
    ok "PIN guardado (solo su hash) en $ENV"
fi

# ---------------------------------------------------------------- 3
paso "3/7 Compilando los programas (la primera vez tarda unos minutos)"
FALLAS=()
publicar() {   # $1 proyecto  $2 destino  $3 nombre
    echo "   · $3 …"
    # Sin internet, las fuentes que no responden se ignoran y se usan los paquetes guardados (~/.nuget/packages)
    if "$DOTNET" restore "$L/apps/$1" $TF --ignore-failed-sources -v q > /tmp/publicar_$1.log 2>&1 &&
       "$DOTNET" publish "$L/apps/$1" -c Release -o "$2" $TF --no-restore -nologo -v q >> /tmp/publicar_$1.log 2>&1; then
        ok "$3 → $2"
    else
        FALLAS+=("$3")
        mal "$3 no compiló (detalle en /tmp/publicar_$1.log)"
        if grep -q "NU1101\|NU1301\|NU1102\|Unable to load the service index" /tmp/publicar_$1.log; then
            ojo "Faltan paquetes de NuGet: la Raspberry necesita internet UNA vez (cable o celular por USB) y volver a instalar"
            [ -f "$2/$(basename "$1").dll" ] && ojo "Se queda funcionando la versión anterior de $3"
        fi
    fi
}
# Si un servicio ya corre, se detiene mientras se reemplaza su programa
for s in hidroponia-portal hidroponia-rack hidroponia-puerta hidroponia-figuras; do sudo systemctl stop "$s" 2>/dev/null || true; done
CENTRO_ACTIVO=$(systemctl is-active hidroponia-centro 2>/dev/null || true)
[ "$CENTRO_ACTIVO" = active ] && sudo systemctl stop hidroponia-centro
publicar Hidroponia.Portal        "$HOME/portal" "Portal"
publicar Hidroponia.CentroControl "$HOME/centro" "Centro de control"
publicar Hidroponia.ControlRack   "$HOME/rack"   "Control del rack (Eric)"
publicar PuertaAutomatica         "$HOME/puerta" "Puerta automática"
publicar Hidroponia.Figuras       "$HOME/figuras" "Editor de figuras"

# ---------------------------------------------------------------- 4
paso "4/7 Servicios (arrancan solos al encender la Raspberry)"
unidad() { sudo tee "/etc/systemd/system/$1.service" >/dev/null; ok "$1"; }

if [ -f "$HOME/portal/Hidroponia.Portal.dll" ]; then unidad hidroponia-portal <<U
[Unit]
Description=Portal del rack firulais (manejo con botones) · puerto 8000
After=network.target

[Service]
User=$YO
WorkingDirectory=$HOME/portal
Environment=DOTNET_ROOT=$HOME/.dotnet
Environment=RACK_DIR=$HOME/rack
EnvironmentFile=$ENV
ExecStart=$DOTNET $HOME/portal/Hidroponia.Portal.dll --puerto 8000
Restart=always
RestartSec=5
# Sin NoNewPrivileges: el portal usa sudo, pero SOLO para lo que permite /etc/sudoers.d/hidroponia-portal
PrivateTmp=yes

[Install]
WantedBy=multi-user.target
U
fi

if [ -f "$HOME/centro/Hidroponia.CentroControl.dll" ] && [ ! -f /etc/systemd/system/hidroponia-centro.service ]; then
unidad hidroponia-centro <<U
[Unit]
Description=Centro de control concurrente del rack de hidroponia (4 hilos)
After=network.target
Conflicts=hidroponia-panel.service hidroponia-rack.service

[Service]
User=$YO
WorkingDirectory=$HOME/centro
Environment=DOTNET_ROOT=$HOME/.dotnet
EnvironmentFile=$ENV
ExecStart=$DOTNET $HOME/centro/Hidroponia.CentroControl.dll --puerto 8080
Restart=on-failure
RestartSec=10
TimeoutStopSec=20
NoNewPrivileges=yes
ProtectSystem=full
PrivateTmp=yes

[Install]
WantedBy=multi-user.target
U
sudo mkdir -p /var/www/html/api && sudo chown "$YO:$YO" /var/www/html/api
fi

if [ -f "$HOME/rack/Hidroponia.ControlRack.dll" ]; then unidad hidroponia-rack <<U
[Unit]
Description=Control del rack con la logica de la puerta automatica (Eric) · puerto 8091
After=network.target
Conflicts=hidroponia-centro.service hidroponia-panel.service

[Service]
User=$YO
WorkingDirectory=$HOME/rack
Environment=DOTNET_ROOT=$HOME/.dotnet
EnvironmentFile=$ENV
ExecStart=$DOTNET $HOME/rack/Hidroponia.ControlRack.dll --puerto 8091
Restart=on-failure
RestartSec=10
TimeoutStopSec=15
NoNewPrivileges=yes
ProtectSystem=full
PrivateTmp=yes

[Install]
WantedBy=multi-user.target
U
fi

if [ -f "$HOME/puerta/PuertaAutomatica.dll" ]; then unidad hidroponia-puerta <<U
[Unit]
Description=Simulacion de puerta automatica · puerto 8090
After=network.target

[Service]
User=$YO
WorkingDirectory=$HOME/puerta
Environment=DOTNET_ROOT=$HOME/.dotnet
ExecStart=$DOTNET $HOME/puerta/PuertaAutomatica.dll --puerto 8090
StandardInput=null
Restart=on-failure
RestartSec=10
NoNewPrivileges=yes
ProtectSystem=full
PrivateTmp=yes

[Install]
WantedBy=multi-user.target
U
fi

if [ -f "$HOME/figuras/Hidroponia.Figuras.dll" ]; then unidad hidroponia-figuras <<U
[Unit]
Description=Editor de figuras geometricas (computacion grafica) · puerto 8092
After=network.target

[Service]
User=$YO
WorkingDirectory=$HOME/figuras
Environment=DOTNET_ROOT=$HOME/.dotnet
ExecStart=$DOTNET $HOME/figuras/Hidroponia.Figuras.dll --puerto 8092
Restart=on-failure
RestartSec=10
NoNewPrivileges=yes
ProtectSystem=full
PrivateTmp=yes

[Install]
WantedBy=multi-user.target
U
fi

# Los tres programas que manejan los GPIO se excluyen entre sí (nunca dos a la vez)
for s in hidroponia-centro hidroponia-panel; do
    if [ -f "/etc/systemd/system/$s.service" ]; then
        sudo mkdir -p "/etc/systemd/system/$s.service.d"
        printf '[Unit]\nConflicts=hidroponia-rack.service\n' | sudo tee "/etc/systemd/system/$s.service.d/excluir-rack.conf" >/dev/null
    fi
done
ok "Centro, panel y control del rack nunca corren al mismo tiempo"

# ---------------------------------------------------------------- 5
paso "5/7 Permisos del portal"
# Ayudante para guardar el token de GitHub desde el portal (lo recibe por la entrada estándar, nunca por argumentos)
sudo tee /usr/local/sbin/hidroponia-token >/dev/null <<'AYU'
#!/bin/bash
# hidroponia-token --estado | --guardar (token por stdin) | --borrar      · solo root
set -u
ENV=/etc/hidroponia/centro.env
[ -f "$ENV" ] || { echo "No existe $ENV: ejecuta el instalador"; exit 1; }
case "${1:-}" in
  --estado) grep -q '^GITHUB_TOKEN=.\+' "$ENV" && echo configurado || echo vacio; exit 0 ;;
  --borrar) T="" ;;
  --guardar)
    IFS= read -r -t 10 T || { echo "No llegó el token"; exit 1; }
    [[ "$T" =~ ^(github_pat_[A-Za-z0-9_]{20,255}|ghp_[A-Za-z0-9]{30,60})$ ]] || { echo "Formato de token inválido"; exit 1; }
    REPO=$(grep '^GITHUB_REPO=' "$ENV" | cut -d= -f2-); REPO=${REPO:-alanibanpontovazquez-hash/hidroponia-firulais}
    # La prueba lee el token de la entrada estándar (-K -): no aparece en la lista de procesos
    CODIGO=$(printf 'header = "Authorization: Bearer %s"\n' "$T" | curl -s -o /dev/null -w '%{http_code}' --max-time 15 -K - "https://api.github.com/repos/$REPO")
    case "$CODIGO" in
      200) MSG="Token guardado y probado ✓ La Raspberry ya puede subir datos a $REPO" ;;
      000) MSG="Token guardado, pero no se pudo probar: la Raspberry no tiene internet ahora" ;;
      401) echo "GitHub rechazó el token (vencido o mal copiado). No se guardó."; exit 1 ;;
      403|404) echo "El token no tiene acceso a $REPO. Revisa Repository access y Contents: Read and write. No se guardó."; exit 1 ;;
      *) echo "GitHub respondió $CODIGO. No se guardó."; exit 1 ;;
    esac ;;
  *) echo "uso: hidroponia-token --estado | --guardar | --borrar"; exit 2 ;;
esac
TMP=$(mktemp /etc/hidroponia/.env.XXXXXX)
T="$T" awk 'BEGIN{t=ENVIRON["T"]} /^GITHUB_TOKEN=/{print "GITHUB_TOKEN=" t; f=1; next} {print} END{if(!f) print "GITHUB_TOKEN=" t}' "$ENV" > "$TMP"
chmod 600 "$TMP"; chown root:root "$TMP"; mv "$TMP" "$ENV"
unset T
systemctl try-restart hidroponia-centro.service >/dev/null 2>&1 &
[ "${1}" = "--borrar" ] && echo "Token borrado" || echo "$MSG"
AYU
sudo chmod 755 /usr/local/sbin/hidroponia-token && sudo chown root:root /usr/local/sbin/hidroponia-token
ok "Ayudante del token de GitHub (/usr/local/sbin/hidroponia-token)"

SYSCTL=$(command -v systemctl); JCTL=$(command -v journalctl)
TMP=$(mktemp)
{
    echo "# Lo que el portal del rack puede hacer con sudo (nada más). Generado por instalar.sh"
    printf "%s ALL=(root) NOPASSWD: " "$YO"
    L1=()
    for u in hidroponia-centro hidroponia-rack hidroponia-panel hidroponia-web hidroponia-puerta hidroponia-figuras hidroponia-portal; do
        for a in start stop restart enable disable; do L1+=("$SYSCTL $a $u"); done
        L1+=("$JCTL -u $u -n 150 --no-pager -o short-iso")
    done
    L1+=("$SYSCTL reboot" "$SYSCTL poweroff")
    L1+=("/usr/local/sbin/hidroponia-token --estado" "/usr/local/sbin/hidroponia-token --guardar" "/usr/local/sbin/hidroponia-token --borrar")
    (IFS=,; echo "${L1[*]}" | sed 's/,/, /g')
} > "$TMP"
if sudo visudo -cf "$TMP" >/dev/null; then
    sudo install -m 440 -o root -g root "$TMP" /etc/sudoers.d/hidroponia-portal
    ok "Regla de sudo limitada a iniciar/detener los servicios del rack, ver registros, guardar el token, reiniciar y apagar"
else
    mal "La regla de sudo no pasó la revisión; el portal funcionará en solo lectura"
fi
rm -f "$TMP"
for g in gpio i2c systemd-journal; do getent group "$g" >/dev/null && sudo usermod -aG "$g" "$YO"; done
ok "$YO en los grupos gpio, i2c y systemd-journal"
if command -v ufw >/dev/null && sudo ufw status | grep -q "Status: active"; then
    for p in 8000 8090 8091 8092; do sudo ufw allow from 10.42.0.0/24 to any port $p proto tcp >/dev/null; done
    ok "Firewall: puertos 8000, 8090, 8091 y 8092 abiertos solo para el hotspot"
fi

# ---------------------------------------------------------------- 6
paso "6/7 Arrancando"
sudo systemctl daemon-reload
for s in hidroponia-portal hidroponia-puerta hidroponia-figuras; do
    [ -f "/etc/systemd/system/$s.service" ] && sudo systemctl enable --now "$s" >/dev/null 2>&1 && ok "$s activo"
done
DUENO=""
for s in hidroponia-centro hidroponia-rack hidroponia-panel; do
    systemctl is-enabled --quiet "$s" 2>/dev/null && { DUENO=$s; break; }
done
[ "$CENTRO_ACTIVO" = active ] && DUENO=hidroponia-centro
[ -z "$DUENO" ] && [ -f /etc/systemd/system/hidroponia-centro.service ] && DUENO=hidroponia-centro && sudo systemctl enable hidroponia-centro >/dev/null 2>&1
if [ -n "$DUENO" ]; then
    sudo systemctl restart "$DUENO" && ok "Controla el rack: $DUENO (se cambia desde el portal)"
fi

# ---------------------------------------------------------------- 7
paso "7/7 Comprobación"
sleep 6
for s in hidroponia-portal hidroponia-centro hidroponia-rack hidroponia-puerta hidroponia-figuras hidroponia-web hidroponia-panel; do
    [ -f "/etc/systemd/system/$s.service" ] || continue
    e=$(systemctl is-active "$s" 2>/dev/null)
    printf "   %-20s %s\n" "$s" "$e"
done
if curl -s --max-time 5 http://localhost:8000/api/resumen | grep -q '"servicios"'; then
    ok "El portal responde"
else
    mal "El portal no responde todavía (revisa: journalctl -u hidroponia-portal -n 30)"
fi
echo
if [ ${#FALLAS[@]} -gt 0 ]; then ojo "No compilaron: ${FALLAS[*]}"; fi
echo -e "${V}LISTO.${N} Desde el celular o la laptop conectados al Wi-Fi firulais abre:"
echo -e "      ${V}http://10.42.0.1:8000${N}"
IPC=$(ip -4 -o addr show eth0 2>/dev/null | awk '{print $4}' | cut -d/ -f1)
[ -n "$IPC" ] && echo "   Por cable: http://$IPC:8000"
