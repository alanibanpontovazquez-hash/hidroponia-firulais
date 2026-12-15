#!/bin/bash
# =====================================================================
#  ENDURECIMIENTO DE SEGURIDAD de la Raspberry "firulais"
#  Cada paso pregunta antes de aplicarse.  Uso:  bash instalador/seguridad.sh
#   1. SSH: solo con llave, sin root, pocos intentos
#   2. FTP: desactivarlo (usar SFTP/scp) o limitarlo al hotspot y a la carpeta del usuario
#   3. Permisos de la base de datos y de los secretos
#   4. Firewall (ufw): solo los puertos del proyecto y solo desde las redes locales
#   5. Revisión final
# =====================================================================
set -e
preguntar() { read -r -p "$1 (s/n): " r; [[ "$r" =~ ^[sS]$ ]]; }

echo "== 1) SSH =="
LLAVES="$HOME/.ssh/authorized_keys"
if [ -s "$LLAVES" ]; then
    echo "  Hay $(grep -c . "$LLAVES") llave(s) autorizada(s) en $LLAVES."
    if preguntar "  ¿Permitir SSH SOLO con llave (se desactiva la contraseña)?"; then
        sudo tee /etc/ssh/sshd_config.d/10-firulais.conf >/dev/null <<EOF
# Equipo 8 · acceso SSH endurecido
PermitRootLogin no
PasswordAuthentication no
KbdInteractiveAuthentication no
PubkeyAuthentication yes
MaxAuthTries 3
LoginGraceTime 30
AllowUsers $USER
X11Forwarding no
EOF
        sudo sshd -t && sudo systemctl reload ssh && echo "  SSH endurecido. Prueba en OTRA terminal que todavía entras antes de cerrar esta."
    fi
else
    echo "  ! No hay llaves en $LLAVES: NO se desactiva la contraseña (te quedarías fuera)."
    echo "    Primero copia tu llave desde la laptop (capítulo 7 de la documentación)."
fi

echo "== 2) FTP (vsftpd) =="
if systemctl list-unit-files | grep -q '^vsftpd'; then
    echo "  FTP manda usuario y contraseña SIN cifrar. SFTP/scp hacen lo mismo cifrado por SSH."
    if preguntar "  ¿Desactivar FTP y usar solo SFTP/scp? (recomendado)"; then
        sudo systemctl disable --now vsftpd
        echo "  FTP desactivado. Desde Windows usa:  scp archivo alan@10.42.0.1:~   o WinSCP/FileZilla en modo SFTP (puerto 22)."
    elif preguntar "  ¿Limitar FTP al hotspot (10.42.0.1), sin anónimos y encerrado en la carpeta del usuario?"; then
        sudo cp /etc/vsftpd.conf "/etc/vsftpd.conf.antes-$(date +%Y%m%d-%H%M)"
        for linea in "anonymous_enable=NO" "local_enable=YES" "write_enable=YES" "chroot_local_user=YES" \
                     "allow_writeable_chroot=YES" "listen_address=10.42.0.1" "userlist_enable=YES" \
                     "userlist_deny=NO" "userlist_file=/etc/vsftpd.userlist" "max_login_fails=3"; do
            clave=${linea%%=*}
            sudo sed -i "/^#\?$clave=/d" /etc/vsftpd.conf
            echo "$linea" | sudo tee -a /etc/vsftpd.conf >/dev/null
        done
        sudo sed -i '/^listen_ipv6=/d; s/^#\?listen=.*/listen=YES/' /etc/vsftpd.conf
        echo "$USER" | sudo tee /etc/vsftpd.userlist >/dev/null
        sudo systemctl restart vsftpd && echo "  FTP limitado al hotspot y solo para $USER."
    fi
fi

echo "== 3) Permisos de datos y secretos =="
[ -f "$HOME/hidroponia.db" ] && chmod 640 "$HOME/hidroponia.db" && echo "  hidroponia.db → 640 (solo $USER escribe)"
chmod 700 "$HOME/.ssh" 2>/dev/null || true
[ -f "$LLAVES" ] && chmod 600 "$LLAVES"
sudo test -f /etc/hidroponia/centro.env && sudo chmod 600 /etc/hidroponia/centro.env && echo "  centro.env → 600 (solo root)"
if [ -f /etc/sudoers.d/010-claude ]; then
    if preguntar "  Existe el permiso temporal de sudo sin contraseña (010-claude). ¿Borrarlo?"; then
        sudo rm /etc/sudoers.d/010-claude && echo "  Borrado: sudo vuelve a pedir contraseña."
    fi
fi

echo "== 4) Firewall (ufw) =="
if command -v ufw >/dev/null || { preguntar "  ufw no está instalado. ¿Instalarlo? (necesita internet)" && sudo apt install -y ufw; }; then
    if preguntar "  ¿Permitir SOLO 22, 80, 5001, 8080 (y 21 si hay FTP) desde el hotspot y la red de casa?"; then
        sudo ufw --force reset >/dev/null
        sudo ufw default deny incoming
        sudo ufw default allow outgoing
        for red in 10.42.0.0/24 192.168.0.0/16; do
            for puerto in 22 80 5001 8080; do sudo ufw allow from "$red" to any port "$puerto" proto tcp >/dev/null; done
            systemctl is-active --quiet vsftpd && sudo ufw allow from "$red" to any port 21 proto tcp >/dev/null
        done
        sudo ufw allow in on wlan0 to any port 67 proto udp >/dev/null    # DHCP del hotspot
        sudo ufw allow in on wlan0 to any port 53 >/dev/null              # DNS del hotspot
        sudo ufw --force enable
        sudo ufw status numbered
    fi
fi

echo "== 5) Revisión =="
echo "  Servicios:"; for s in ssh nginx vsftpd hidroponia-centro hidroponia-web; do printf "    %-20s %s\n" "$s" "$(systemctl is-active $s 2>/dev/null)"; done
echo "  Puertos escuchando:"; sudo ss -tlnp | awk 'NR>1{print "    "$4}' | sort -u
echo "  Recuerda: cambiar la contraseña de alan si alguna vez se compartió (passwd) y la del Wi-Fi firulais."
