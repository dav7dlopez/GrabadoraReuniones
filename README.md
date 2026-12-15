# Meeting Audio Recorder 2.0.4

Grabadora local y portable para Windows 11: mezcla el micrófono elegido y el audio reproducido por el dispositivo de salida elegido (WASAPI loopback) en un único archivo. No se conecta a Teams ni a Internet. Para MP3 utiliza un perfil de voz nítida: mono a 96 kbps, pensado para reducir sustancialmente el tamaño sin comprometer la inteligibilidad ni la transcripción.

## Uso (una página)

1. Descargue y descomprima `MeetingAudioRecorder-2.0.4-win-x64-portable.zip` en una carpeta donde tenga permiso de escritura.
2. Abra `MeetingAudioRecorder.exe`. En **Configuración**, elija como salida el endpoint de sus auriculares USB (por ejemplo, *Plantronics/Poly Blackwire 3225 Series*) y como micrófono su entrada correspondiente. Seleccione MP3 (recomendado) o WAV y la carpeta de destino.
3. Al abrir, las dos barras monitorizan los dispositivos sin grabar ni generar eco. Compruebe que reaccionan al hablar y reproducir audio.
4. Use **Pausar** y **Reanudar** para excluir tramos del MP3 o WAV sin insertar silencio. **Detener** guarda lo ya grabado incluso si está en pausa. Inicie la grabación para la reunión y pulse **Detener** al terminar. Puede confirmar un nombre y ubicación; si cancela ese diálogo se conserva la grabación con su nombre automático.
5. Para transcribir una reunión ya guardada, pulse **Transcribir…**, seleccione un MP3 de la carpeta de grabaciones configurada y pulse **Iniciar transcripción**. La ventana muestra el porcentaje, el audio procesado y una estimación de tiempo restante. El resultado Markdown se guarda junto a la carpeta de grabaciones, en `Transcripciones/`.

La aplicación guarda la configuración de dispositivos por ID y nombre de respaldo, formato, ganancias, carpeta, preferencia de guardado y tamaño de ventana en `data/settings.json`. Si el archivo se corrompe se conserva una copia `.bak` y se cargan valores seguros. Las grabaciones se guardan por defecto en `Recordings/` y los registros técnicos rotatorios en `logs/`, todo junto al ejecutable. No requiere instalación, privilegios de administrador, .NET, drivers virtuales ni registro de Windows.

## Arquitectura

```text
WASAPI loopback (salida) ─┐
                          ├─ buffers independientes ─ formato float 48 kHz estéreo ─ mezcla/limitador ─ WAV temporal ─ MP3 o WAV
WASAPI capture (micrófono)┘
```

Los callbacks nunca escriben al disco: colocan datos en búferes. Un escritor de reloj fijo incorpora silencio cuando un origen no entrega datos; así el archivo progresa incluso durante silencios. Se convierten frecuencia y canales antes de la mezcla. El WAV temporal se mantiene hasta que el MP3 se haya creado correctamente; si Media Foundation no puede codificar MP3 se conserva un WAV válido.

## Transcripción local

El portable incorpora `whisper.cpp` y el modelo multilingüe cuantizado `ggml-small-q5_1` (aprox. 181 MiB). El motor se compila con su runtime de Visual C++ estático y para CPU x64 genérica, sin AVX, AVX2 ni BMI2: no necesita instalar el redistribuible de Visual C++ y funciona también en procesadores antiguos. La transcripción procesa directamente el MP3 original con su decodificador local; el archivo nunca se modifica. No usa cuentas, Internet, APIs ni servicios externos durante su ejecución.

La ventana de transcripción es independiente de la grabadora. El motor se inicia con prioridad baja y dos hilos de CPU para que se pueda iniciar otra grabación mientras se transcribe. Esto protege la captura de audio, aunque la transcripción tardará más si el equipo está grabando simultáneamente. El porcentaje refleja el avance confirmado por Whisper y puede mantenerse fijo dentro de una ventana de audio. Mientras el motor trabaja, se muestra la fase y el tiempo transcurrido; el tiempo restante es orientativo. El 100 % se muestra al guardar el Markdown.

## Pruebas y validación

`dotnet test MeetingAudioRecorder.sln -c Release` ejecuta pruebas de mezcla, silencio, ganancia/limitación, nombres y configuración. La acción de GitHub restaura, compila, prueba, compila localmente el motor `whisper.cpp`, descarga el modelo incluido, publica `win-x64` autocontenido, crea el ZIP, calcula SHA-256 y lo adjunta a los artifacts; con una etiqueta `v*` también lo adjunta a la Release.

Pruebas manuales obligatorias en Windows 11: (1) YouTube + voz 30 s; (2) llamada de Teams; (3) solo micrófono; (4) solo salida; (5) sesión larga; (6) desconexión USB. Consulte que ambas barras reaccionen antes de la primera reunión.

## Limitaciones conocidas

- Solo Windows 10/11 x64; requiere que Windows exponga WASAPI y que el endpoint no esté bloqueado por una política corporativa.
- El modo MP3 utiliza Media Foundation incluida en Windows. Si no está disponible, se conserva WAV.
- La transcripción está optimizada para reuniones en español, pero puede equivocarse en nombres propios, siglas, solapamientos de voces y audio deficiente. No identifica con fiabilidad a cada interlocutor.
- La primera versión de transcripción usa CPU para maximizar compatibilidad; no depende de GPU, NPU ni controladores adicionales.
- No se han validado aquí dispositivos Plantronics físicos ni el ejecutable final: esta máquina no dispone de Windows ni del SDK .NET. La acción de Windows genera el artifact verificable.
- La grabación puede estar sujeta a políticas internas o legislación; obtenga el consentimiento necesario.
