#!/bin/bash
# =====================================================================
#  INSTALA EL CENTRO DE CONTROL CONCURRENTE en la Raspberry "firulais"
#   · Compila Hidroponia.CentroControl (4 hilos) y lo deja como servicio
#   · Reemplaza al panel anterior (hidroponia-panel), que usa los mismos GPIO
#   · Guarda el PIN del operador (solo su hash) y el token de GitHub en
#     /etc/hidroponia/centro.env  (root, permisos 600; NO va al repositorio)
#  Uso (en la Raspberry, dentro de la carpeta del paquete):
#     bash instalador/instalar_centro.sh
# =====================================================================
set -e
D="$(cd "$(dirname "$0")/.." && pwd)"          # raíz del paquete / repositorio
L="$D/HidroponiaLib"
DESTINO="$HOME/centro"
ENV=/etc/hidroponia/centro.env
export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1

[ -d "$L/apps/Hidroponia.CentroControl" ] || { echo "No encuentro $L/apps/Hidroponia.CentroControl"; exit 1; }
command -v dotnet >/dev/null || { echo "No encuentro .NET en ~/.dotnet (instálalo con instalar_todo.sh)"; exit 1; }

echo "== 1) Compilar el centro de control =="
cd "$L"
dotnet publish apps/Hidroponia.CentroControl -c Release -o "$DESTINO"

echo "== 2) Credenciales (no se muestran ni se guardan en el repositorio) =="
sudo mkdir -p /etc/hidroponia
sudo chmod 700 /etc/hidroponia
if sudo test -f "$ENV" && [ "${1:-}" != "--cambiar" ]; then
    echo "  Ya existe $ENV (para cambiar PIN o token: bash instalador/instalar_centro.sh --cambiar)"
else
    while true; do
        read -r -s -p "  PIN del operador para la página de control (4 a 8 dígitos): " PIN; echo
        read -r -s -p "  Repite el PIN: " PIN2; echo
        [[ "$PIN" =~ ^[0-9]{4,8}$ ]] && [ "$PIN" = "$PIN2" ] && break
        echo "  El PIN debe tener de 4 a 8 dígitos y coincidir. Intenta otra vez."
    done
    SAL=$(head -c 12 /dev/urandom | od -An -tx1 | tr -d ' \n')
    HASH=$(printf '%s%s' "$SAL" "$PIN" | sha256sum | cut -d' ' -f1)
    unset PIN PIN2
    read -r -p "  Repositorio de GitHub [alanibanpontovazquez-hash/hidroponia-firulais]: " REPO
    REPO=${REPO:-alanibanpontovazquez-hash/hidroponia-firulais}
    echo "  Token de GitHub de acceso fino SOLO para $REPO con permiso Contents: Read and write."
    read -r -s -p "  Pégalo aquí (Enter para dejar la nube apagada): " TOKEN; echo
    sudo tee "$ENV" >/dev/null <<EOF
# Centro de control · secretos (root, 600). No copiar a ningún repositorio.
CENTRO_PIN_SHA256=$SAL:$HASH
GITHUB_REPO=$REPO
GITHUB_RAMA=datos
GITHUB_TOKEN=$TOKEN
NUBE_MINUTOS=5
EOF
    unset TOKEN
    sudo chown root:root "$ENV"
    sudo chmod 600 "$ENV"
    echo "  Guardado en $ENV (permisos 600)"
fi

echo "== 3) Servicio hidroponia-centro (reemplaza a hidroponia-panel) =="
SIEMBRA=$(grep -o -- '--siembra [0-9-]*' /etc/systemd/system/hidroponia-panel.service 2>/dev/null | awk '{print $2}' || true)
sudo systemctl disable --now hidroponia-panel 2>/dev/null || true
sudo mkdir -p /var/www/html/api && sudo chown "$USER:$USER" /var/www/html/api
sudo tee /etc/systemd/system/hidroponia-centro.service >/dev/null <<UNIT
[Unit]
Description=Centro de control concurrente del rack de hidroponia (4 hilos)
After=network.target
Conflicts=hidroponia-panel.service

[Service]
User=$USER
WorkingDirectory=$DESTINO
Environment=DOTNET_ROOT=$HOME/.dotnet
EnvironmentFile=$ENV
ExecStart=$HOME/.dotnet/dotnet $DESTINO/Hidroponia.CentroControl.dll --puerto 8080${SIEMBRA:+ --siembra $SIEMBRA}
Restart=on-failure
RestartSec=10
TimeoutStopSec=20
# Endurecimiento: sin escalar privilegios, /usr y /boot de solo lectura, /tmp privado
NoNewPrivileges=yes
ProtectSystem=full
PrivateTmp=yes

[Install]
WantedBy=multi-user.target
UNIT
sudo systemctl daemon-reload
sudo systemctl enable --now hidroponia-centro

echo "== 4) Prueba =="
sleep 8
systemctl is-active hidroponia-centro
curl -s http://localhost:8080/api/estado | python3 -c "
import json,sys
d=json.load(sys.stdin)
for h in d['hilos']: print('  ', h['nombre'].ljust(18), 'activo' if h['activo'] else 'DETENIDO', '· vueltas', h['vueltas'])
print('   Nube:', d['nube'])"
echo
echo "Listo. Página de control (celular en el Wi-Fi firulais):  http://10.42.0.1:8080"
echo "Ver el centro en vivo:   journalctl -u hidroponia-centro -f"
echo "Volver al panel anterior: sudo systemctl disable --now hidroponia-centro && sudo systemctl enable --now hidroponia-panel"
