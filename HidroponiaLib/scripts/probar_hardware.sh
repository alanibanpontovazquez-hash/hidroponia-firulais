#!/bin/bash
# Prueba uno por uno los componentes del rack de hidroponía.
# Uso en la Raspberry:   bash probar_hardware.sh
# No necesita .NET: usa comandos del sistema (pinctrl, i2c-tools, /sys).

VERDE='\033[1;32m'; ROJO='\033[1;31m'; AMAR='\033[1;33m'; NORMAL='\033[0m'
ok()    { echo -e "  ${VERDE}✔ $1${NORMAL}"; }
falla() { echo -e "  ${ROJO}✘ $1${NORMAL}"; }
aviso() { echo -e "  ${AMAR}! $1${NORMAL}"; }
pausa() { read -r -p "  Presiona Enter para continuar..."; }

# Pines (numeración BCM), los mismos de la librería
LED_ROJO=17; LED_AMARILLO=27; LED_VERDE=22
RELE_BOMBA=5; RELE_LAMPARAS=6

echo "=============================================="
echo " Prueba del hardware del rack de hidroponía"
echo "=============================================="

# ---------------------------------------------------------------- LEDs
echo -e "\n1) LEDs del semáforo"
for par in "$LED_VERDE:verde" "$LED_AMARILLO:amarillo" "$LED_ROJO:rojo"; do
    pin=${par%%:*}; color=${par##*:}
    pinctrl set "$pin" op dh
    echo "  Debe estar encendido el LED $color (GPIO$pin)."
    sleep 2
    pinctrl set "$pin" op dl
done
read -r -p "  ¿Se encendieron los 3 LEDs en orden verde, amarillo, rojo? (s/n) " r
[[ $r == s* ]] && ok "LEDs correctos" || falla "Revisa: LED al revés (pata larga hacia la resistencia), fila de la protoboard o cable a tierra"

# ---------------------------------------------------------- Relevadores
echo -e "\n2) Relevadores (deja la bomba DESENCHUFADA; solo escucha el clic)"
for par in "$RELE_BOMBA:K1 bomba" "$RELE_LAMPARAS:K2 lámparas"; do
    pin=${par%%:*}; nombre=${par#*:}
    echo "  $nombre (GPIO$pin): ENCENDIDO por 2 s..."
    pinctrl set "$pin" op dl      # el módulo es activo en bajo: 0 V enciende
    sleep 2
    pinctrl set "$pin" op dh
    echo "  $nombre: apagado."
    sleep 1
done
read -r -p "  ¿Escuchaste 2 clics por relevador y se prendió su foquito? (s/n) " r
[[ $r == s* ]] && ok "Relevadores correctos" || falla "Revisa VCC (pin 2), GND (pin 34), IN1 (pin 29) e IN2 (pin 31)"

# -------------------------------------------------------------- DS18B20
echo -e "\n3) Sensor de temperatura del agua DS18B20 (1-Wire)"
sondas=$(ls -d /sys/bus/w1/devices/28-* 2>/dev/null)
if [[ -z $sondas ]]; then
    falla "No se encontró el DS18B20. Revisa: 1-Wire activado, cable amarillo al pin 7 y resistencia de 4.7 kΩ entre amarillo y 3.3 V"
else
    for s in $sondas; do
        if crudo=$(cat "$s/temperature" 2>/dev/null) && [[ -n $crudo ]]; then
            ok "$(basename "$s"): $(awk "BEGIN{printf \"%.2f\", $crudo/1000}") °C"
        else
            falla "$(basename "$s") no respondió"
        fi
    done
    echo "  Tip: aprieta la punta con la mano y vuelve a correr la prueba: debe subir."
fi

# ---------------------------------------------------------------- DHT22
echo -e "\n4) Sensor de temperatura y humedad del aire DHT22"
iio=/sys/bus/iio/devices/iio:device0
if [[ ! -d $iio ]]; then
    falla "No se encontró el DHT22. Falta la línea dtoverlay=dht11,gpiopin=23 en /boot/firmware/config.txt (y reiniciar)"
else
    leido=0
    for intento in 1 2 3 4 5; do
        t=$(cat "$iio/in_temp_input" 2>/dev/null) && h=$(cat "$iio/in_humidityrelative_input" 2>/dev/null)
        if [[ -n $t && -n $h ]]; then
            ok "Temperatura del aire: $(awk "BEGIN{printf \"%.1f\", $t/1000}") °C · Humedad: $(awk "BEGIN{printf \"%.1f\", $h/1000}") %"
            leido=1; break
        fi
        sleep 2.2   # el DHT22 necesita 2 s entre lecturas; a veces falla una
    done
    [[ $leido == 1 ]] || falla "El DHT22 no respondió en 5 intentos. Revisa VCC a 3.3 V, GND y OUT al pin 16"
fi

# --------------------------------------------------------------- BH1750
echo -e "\n5) Sensor de luz BH1750 (I2C)"
if ! command -v i2ctransfer >/dev/null; then
    falla "Falta i2c-tools: sudo apt install -y i2c-tools"
elif [[ ! -e /dev/i2c-1 ]]; then
    falla "I2C no está activado: sudo raspi-config nonint do_i2c 0 y reinicia"
elif ! i2ctransfer -y 1 w1@0x23 0x01 2>/dev/null; then
    falla "No responde en la dirección 0x23. Revisa SDA (pin 3), SCL (pin 5), VCC a 3.3 V, GND y ADDR a GND"
else
    i2ctransfer -y 1 w1@0x23 0x10
    sleep 0.2
    set -- $(i2ctransfer -y 1 r2@0x23)
    ok "Luz: $(( ( ($1 << 8) | $2 ) * 10 / 12 )) lux"
    echo "  Tip: tapa el sensor con la mano y vuelve a correr la prueba: debe bajar casi a 0."
fi

echo -e "\nListo. Si todo salió ✔, ya puedes correr la demo de la librería:"
echo "  cd ~/proyectos/HidroponiaLib && dotnet run --project apps/Hidroponia.Demo"
