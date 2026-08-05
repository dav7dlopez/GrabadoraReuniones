# Meeting Audio Recorder 1.0.0

Grabadora local y portable para Windows 11: mezcla el micrófono elegido y el audio reproducido por el dispositivo de salida elegido (WASAPI loopback) en un único archivo. No se conecta a Teams ni a Internet.

## Uso (una página)

1. Descargue y descomprima `MeetingAudioRecorder-1.0.0-win-x64-portable.zip` en una carpeta donde tenga permiso de escritura.
2. Abra `MeetingAudioRecorder.exe`. En **Configuración**, elija como salida el endpoint de sus auriculares USB (por ejemplo, *Plantronics/Poly Blackwire 3225 Series*) y como micrófono su entrada correspondiente. Seleccione MP3 (recomendado) o WAV.
3. Antes de una reunión, pulse **Iniciar grabación** y confirme que las dos barras de nivel reaccionan al hablar y reproducir audio. Detenga esa prueba; puede borrar el archivo generado.
4. Inicie la grabación para la reunión y pulse **Detener** al terminar. Abra la carpeta de grabaciones para acceder al resultado.

La aplicación guarda la configuración en `data/settings.json`, las grabaciones en `Recordings/` y los registros técnicos rotatorios en `logs/`, todo junto al ejecutable. No requiere instalación, privilegios de administrador, .NET, drivers virtuales ni registro de Windows.

## Arquitectura

```text
WASAPI loopback (salida) ─┐
                          ├─ buffers independientes ─ formato float 48 kHz estéreo ─ mezcla/limitador ─ WAV temporal ─ MP3 o WAV
WASAPI capture (micrófono)┘
```

Los callbacks nunca escriben al disco: colocan datos en búferes. Un escritor de reloj fijo incorpora silencio cuando un origen no entrega datos; así el archivo progresa incluso durante silencios. Se convierten frecuencia y canales antes de la mezcla. El WAV temporal se mantiene hasta que el MP3 se haya creado correctamente; si Media Foundation no puede codificar MP3 se conserva un WAV válido.

## Pruebas y validación

`dotnet test MeetingAudioRecorder.sln -c Release` ejecuta pruebas de mezcla, silencio, ganancia/limitación, nombres y configuración. La acción de GitHub restaura, compila, prueba, publica `win-x64` autocontenido, crea el ZIP, calcula SHA-256 y lo adjunta a los artifacts; con una etiqueta `v*` también lo adjunta a la Release.

Pruebas manuales obligatorias en Windows 11: (1) YouTube + voz 30 s; (2) llamada de Teams; (3) solo micrófono; (4) solo salida; (5) sesión larga; (6) desconexión USB. Consulte que ambas barras reaccionen antes de la primera reunión.

## Limitaciones conocidas

- Solo Windows 10/11 x64; requiere que Windows exponga WASAPI y que el endpoint no esté bloqueado por una política corporativa.
- El modo MP3 utiliza Media Foundation incluida en Windows. Si no está disponible, se conserva WAV.
- No se han validado aquí dispositivos Plantronics físicos ni el ejecutable final: esta máquina no dispone de Windows ni del SDK .NET. La acción de Windows genera el artifact verificable.
- La grabación puede estar sujeta a políticas internas o legislación; obtenga el consentimiento necesario.
