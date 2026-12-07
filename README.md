# Nexora

Aplicación tipo Discord para una comunidad privada: chat de texto, voz y pantalla compartida. Arquitectura y fases en [plan-arquitectura-y-fases.md](plan-arquitectura-y-fases.md).

Estado: Fases 1 y 2 completas (API, infraestructura y cliente web con chat) y Fase 3 completa: backend (voz con LiveKit: tokens, estado visible por webhooks y revocación) y cliente web de voz. La pantalla compartida (Fase 4) también está completa en backend y cliente web.

## Requisitos

- .NET SDK 10
- Docker (compose v2)
- Node 22 (cliente web y hooks de git)

## Infraestructura local

```
cp infra/.env.example infra/.env     # rellena los secretos; el archivo no se versiona
docker compose -f infra/docker-compose.yml up -d --build
```

Levanta la API (http://127.0.0.1:8080), PostgreSQL, Redis (puerto 6380), MinIO (9000/9001) y LiveKit (7880 señalización, 7881 TCP y 7882 UDP de medios). Todos los puertos escuchan solo en 127.0.0.1. Comprobación: `curl http://127.0.0.1:8080/health`.

Para parar y borrar los datos: `docker compose -f infra/docker-compose.yml down -v`.

## Voz y pantalla compartida (Fases 3 y 4, backend)

Los medios pasan siempre por LiveKit (no hay WebRTC propio). La API valida que el usuario es miembro del servidor, emite un token de vida corta y recibe los webhooks de LiveKit para mostrar a todos quién está en cada canal de voz. El navegador nunca recibe el secreto de LiveKit.

| Qué | Contrato |
|---|---|
| `POST /api/servers/{serverId}/channels/{channelId}/voice/token` | Solo miembros y solo canales de voz. 200 `{url, token, room}`; 404 si no es miembro o el canal no existe; 400 si el canal es de texto; 409 si la sala está llena; 429 por límite (20 por minuto y usuario). `url` es la URL pública de LiveKit (`LIVEKIT_PUBLIC_URL`) y `room` es `voice-{channelId sin guiones}`. El token dura 10 min (solo vale para entrar), da `roomJoin` en esa sala, publicar solo micrófono y pantalla compartida (`canPublishSources`: `microphone`, `screen_share` y `screen_share_audio`; ni cámara ni datos), suscribirse, y no puede enviar datos ni cambiar su nombre o metadatos. La identidad del participante es el ID de usuario y el nombre, su displayName. Pedir el token de otro canal saca al usuario del anterior. |
| `GET /api/servers/{serverId}/voice` | Estado inicial: `[{channelId, version, participants: [{userId, displayName, selfMute, selfDeaf, screenSharing}]}]`, uno por cada canal de voz, con los participantes por orden de entrada. `screenSharing` es true mientras el participante tiene publicada una pista de pantalla (para marcar «En vivo» en el listado de canales aunque no estés en la llamada). |
| `PUT /api/servers/{serverId}/voice/me` | `{selfMute, selfDeaf}` (ambos obligatorios). 204; 409 si el usuario no está en un canal de voz de ese servidor. Ensordecerse implica silenciarse. Es la señal visible para los demás: silenciar la pista es cosa del cliente. |
| Evento SignalR `VoiceStateChanged` | `{serverId, channelId, version, participants}`: estado completo del canal tras cada cambio (cada participante lleva `screenSharing`). El cliente descarta los eventos con `version` menor o igual a la que ya tiene del canal. Ver `RealtimeEvents.cs`. |
| `POST /api/livekit/webhook` | Solo para LiveKit (anónimo, pero exige la firma: cabecera `Authorization` con un JWT firmado con la clave de la API que incluye el sha256 del cuerpo; sin firma o manipulado, 401). Procesa `participant_joined`, `participant_left`, `room_finished` y, solo cuando la fuente es `SCREEN_SHARE`, `track_published` y `track_unpublished` (marcan o quitan `screenSharing`, con el mismo control de versiones y atómico en Redis; un `track_unpublished` de una pista anterior no apaga la nueva, y al salir el participante vuelve a false). La reconciliación periódica corrige `screenSharing` con las pistas reales de `ListParticipants`. LiveKit envía estos webhooks sin configuración adicional (`infra/` no cambia). En producción no debe ser accesible desde fuera. |

**Revocación.** Un token no corta una conexión ya abierta, así que la API usa RoomService de LiveKit: al expulsar o abandonar el servidor saca al usuario de las salas de voz de ese servidor; al borrar un canal de voz borra su sala y al borrar el servidor, todas las suyas. Antes de aplicar cada una se comprueba que sigue procediendo (si el usuario ya volvió a entrar al servidor o al canal, se descarta). Cada una se anota en la tabla `VoiceCleanups` (outbox, en la misma transacción) y se reintenta cada minuto si LiveKit no responde. Ninguna petición espera más de `LiveKit__RequestTimeoutSeconds` (3 s) a LiveKit. Cada minuto, además, se reconcilia el estado con `ListParticipants` por si se perdió o llegó desordenado algún webhook, y se saca de las salas a quien ya no sea miembro.

**Configuración de la API** (variables de entorno; en el compose ya están cableadas):

```
LiveKit__Url=<URL interna de LiveKit, p. ej. http://livekit:7880>
LiveKit__PublicUrl=<URL que ve el navegador, p. ej. ws://localhost:7880>
LiveKit__ApiKey=<clave de la API de LiveKit>
LiveKit__ApiSecret=<secreto, 32 bytes o más>
```

Opcionales: `LiveKit__TokenMinutes` (10), `LiveKit__MaxParticipantsPerRoom` (25), `LiveKit__RequestTimeoutSeconds` (3), `LiveKit__ReconcileSeconds` (60) `RateLimiting__VoicePermitLimit`/`VoiceWindowSeconds` (tokens: 20 por minuto y usuario) y `RateLimiting__VoiceStatePermitLimit`/`VoiceStateWindowSeconds` (`PUT voice/me`: 120 por minuto y usuario, aparte para no bloquear reconexiones).

**LiveKit en local.** `infra/livekit.yaml` anuncia `rtc.node_ip: 127.0.0.1` y el compose publica 7881/TCP y 7882/UDP solo en 127.0.0.1: sirve para un navegador del mismo equipo que Docker. El webhook apunta a `http://api:8080/api/livekit/webhook` y su clave (solo el nombre, no el secreto) se sustituye al arrancar desde `LIVEKIT_API_KEY`: no hay claves en archivos versionados.

**Qué cambiar en producción (Fase 6, no implementado):** `LIVEKIT_PUBLIC_URL` con `wss://` y TLS; `rtc.node_ip` o `use_external_ip` con la IP pública del servidor; publicar el rango UDP/TCP de medios en esa IP; TURN/TLS (puerto 443) para redes restrictivas; y bloquear `/api/livekit/webhook` desde el exterior (que solo lo alcance LiveKit).

## API sin contenedor

Necesita PostgreSQL, Redis y un almacén compatible con S3 (MinIO) accesibles, y estas variables de entorno (la clave de firma debe tener 32 bytes o más):

```
ConnectionStrings__Default=<cadena de conexión de Npgsql>
Jwt__SigningKey=<secreto aleatorio>
Redis__ConnectionString=<host:puerto,password=...>
S3__Endpoint=<URL interna, p. ej. http://localhost:9000>
S3__PublicEndpoint=<URL que ve el navegador; por defecto, S3__Endpoint>
S3__AccessKey=<clave de acceso>
S3__SecretKey=<clave secreta>
S3__Bucket=<bucket; se crea al arrancar si no existe>
LiveKit__Url=<URL interna de LiveKit, p. ej. http://localhost:7880>
LiveKit__PublicUrl=<URL de LiveKit que ve el navegador, p. ej. ws://localhost:7880>
LiveKit__ApiKey=<clave de la API de LiveKit>
LiveKit__ApiSecret=<secreto de LiveKit, 32 bytes o más>
Auth__CookieSecure=false            # solo para desarrollo por HTTP
Database__MigrateOnStartup=true     # aplica las migraciones al arrancar
```

```
dotnet run --project api/src/Nexora.Api
```

## Pruebas

```
dotnet test api/Nexora.slnx
```

Usan PostgreSQL, Redis, MinIO y LiveKit reales con Testcontainers (las mismas imágenes que el compose), así que Docker debe estar en marcha. La prueba con LiveKit real (`LiveKitRealTests`) además levanta el CLI oficial de LiveKit (`livekit/livekit-cli`, fijado por digest) como participante WebRTC y un túnel de Testcontainers (`testcontainers/sshd`) para recibir los webhooks en el equipo de pruebas; no hay un cliente WebRTC razonable en .NET y el audio en navegador se verifica en las e2e del cliente web (`web/e2e/voz.spec.ts`).

## Cliente web

React + TypeScript (Vite), con React Router y CSS propio. Cubre la Fase 1 (registro e inicio de sesión, servidores, canales, invitaciones, miembros y roles), el chat de la Fase 2 y la voz de la Fase 3 y la pantalla compartida de la Fase 4.

```
cd web
npm ci
npm run dev        # http://localhost:5173
```

En desarrollo, Vite hace de proxy de `/api` y `/health` hacia la API (por defecto `http://localhost:8080`), así que es el mismo origen y no hace falta CORS. Para otro destino: `cp .env.example .env.local` y cambia `VITE_API_TARGET`.

El access token vive solo en memoria; la sesión se restaura con la cookie HttpOnly de refresh. Los refresh se serializan (una sola petición en vuelo por pestaña y `navigator.locks` entre pestañas) porque la API trata dos refresh simultáneos con la misma cookie como reutilización y revoca la sesión.

**Voz.** Un clic en un canal de voz pide un token a la API (`POST .../voice/token`), se conecta a LiveKit con `livekit-client` y publica el micrófono. Solo hay una sala a la vez: entrar en otro canal desconecta del anterior y conserva el silencio y el ensordecido. Junto a cada canal de voz se ve quién está dentro (con iconos de silenciado y ensordecido), aunque no estés tú; el estado viene de `GET /voice` (se recarga tras cada `Ready`) y del evento `VoiceStateChanged`, descartando versiones menores o iguales a la que ya se tiene. El panel de voz, debajo del contenido, muestra canal, servidor, estado (conectando, conectado, reconectando) y los botones Silenciar, Ensordecer y Desconectar; también permite elegir micrófono y altavoz (se recuerda solo el `deviceId` en localStorage; sin `setSinkId`, p. ej. Firefox, se usa el altavoz del sistema).

- Sin permiso de micrófono (o sin micrófono) se entra solo escuchando y los demás te ven silenciado; «Activar micrófono» lo reintenta.
- Ensordecer silencia al momento todo el audio remoto y el micrófono; al quitarlo se restaura el silencio previo. Silenciar y ensordecer se aplican primero a la pista local y después se avisa con `PUT .../voice/me` (con reintentos); si el micrófono no se puede cerrar, se deshace el cambio y se avisa.
- Se desconecta al cerrar sesión, al cerrar la pestaña, al perder la membresía (expulsión, abandono, borrado del servidor) y al borrar el canal. Las reconexiones internas de LiveKit no piden token nuevo; si la sala se pierde del todo, se informa y se ofrece «Volver a entrar» (no hay reconexión en bucle).
- El token y la URL de LiveKit nunca se escriben en la consola (`livekit-client` va con el registro silenciado).

```
npm run build      # tsc + vite build
npm run lint
npm test           # Vitest
```

Pruebas E2E (Playwright, solo Chromium) contra la API real: antes hay que levantarla con `docker compose -f infra/docker-compose.yml up -d --build`, con `AUTH_COOKIE_SECURE=false` en `infra/.env` (el cliente corre en HTTP local). Con la primera ejecución sobre una base vacía se crea un usuario base (guardado en `web/e2e/.auth/`, ignorado por git); si la base ya tiene usuarios (la API responde 403), define `E2E_BASE_EMAIL` y `E2E_BASE_PASSWORD` o reinicia con `down -v`. Tras un `down -v`, el setup detecta que `base.json` quedó obsoleto y crea otro usuario base si la base está vacía; si no puede, indica borrar `web/e2e/.auth/`. Una vez, `npx playwright install chromium`.

**Límite de peticiones.** `/api/auth` limita las peticiones por IP (20 por minuto por defecto) y las E2E hacen muchas más (cada prueba registra usuarios y cada carga de página renueva la sesión). Para las E2E locales pon `RATE_LIMITING_ENABLED=false` en `infra/.env` y reconstruye la API (`docker compose -f infra/docker-compose.yml up -d --build api`). **Nunca lo desactives en producción.** Si la API responde 429, el setup y los helpers fallan enseguida con un mensaje que lo indica, sin esperas.

Cada prueba crea sus propios usuarios y servidores por la API (los usuarios inician sesión con la cookie de refresh de su contexto de navegador, sin pasar por el formulario de login salvo en las pruebas de login). Los datos no se limpian: usa una base local desechable. Solo el registro de los propietarios usa la invitación base de la ejecución y abandonan el servidor base al crearse.

```
npm run test:e2e      # también guarda capturas en web/e2e-capturas/
npm run test:e2e:ui
E2E_TRACE=1 npm run test:e2e   # trazas de Playwright (por defecto desactivadas)
```

**Las trazas (`E2E_TRACE=1` o `--trace`) contienen las contraseñas efímeras de prueba y las cabeceras `Authorization: Bearer`.** No las adjuntes a issues, PR ni artefactos públicos de CI. `npm run lint` comprueba también los tipos de `e2e/`.

Las pruebas de pantalla compartida (`e2e/pantalla.spec.ts`) usan además LiveKit real y `getDisplayMedia` real: en el Chromium de Playwright 1.65.2 funciona sin diálogo con los flags de voz (`--use-fake-ui-for-media-stream`), capturando la pestaña con su audio; `--auto-accept-this-tab-capture` y `--auto-select-desktop-capture-source` dan el mismo resultado, así que no se añaden. Como una pestaña estática casi no produce fotogramas, la página que comparte lleva un cuadrado animado. Comprueban que el vídeo avanza (`requestVideoFrameCallback`), que sin mirar no hay receptores de vídeo WebRTC, la marca del listado, la limpieza (pistas `ended`), la pantalla completa y el diseño a 360, 800 y 1280 px. Dejar de compartir desde la barra del navegador se simula emitiendo `ended` en la pista (`stop()` no lo emite).

Las pruebas de voz (`e2e/voz.spec.ts`) usan el LiveKit real del compose y el micrófono falso de Chromium: la configuración de Playwright añade `--use-fake-ui-for-media-stream` y `--use-fake-device-for-media-stream` y concede el permiso `microphone`. Necesitan que el navegador alcance LiveKit (`LIVEKIT_PUBLIC_URL`, `ws://localhost:7880`, y los puertos 7881/7882) y, como el resto, `RATE_LIMITING_ENABLED=false` en local: cada prueba registra 3 o 4 usuarios.

**Pantalla compartida (Fase 4).** El panel de voz tiene «Compartir pantalla» / «Dejar de compartir» (`aria-pressed`; si el navegador no tiene `getDisplayMedia`, p. ej. el móvil, se oculta y se explica). Publica con `setScreenShareEnabled` a 1080p y 15 fps, `contentHint` «detail» (prioriza la nitidez del texto), simulcast (capas 360p y 720p además de la alta) y audio del sistema si el navegador lo da (Chrome/Edge en Windows; en otros se publica solo el vídeo y se avisa de forma discreta). La Room usa `adaptiveStream` y `dynacast`. Cancelar el diálogo del navegador no muestra error; dejar de compartir desde la barra del navegador actualiza la interfaz.
- **Suscripción manual** (`autoSubscribe: false`): el micrófono se pide al aparecer, pero el vídeo y el audio de una pantalla ajena solo se suscriben mientras alguien la mira, y se sueltan al dejar de verla. Ensordecer silencia también el audio de pantalla.
- **Convivencia con el chat:** con la llamada del servidor activa, el encabezado del área principal ofrece «Chat» y «Transmisiones (n)». La vista de transmisiones (`StreamStage`) muestra una en grande (la propia es una vista previa local, sin suscripción) con botón accesible de pantalla completa (Fullscreen API) y la lista de transmisiones con «Ver». El chat se desmonta mientras se ven transmisiones (los mensajes nuevos cuentan como no leídos y el borrador del compositor no se conserva); «Chat» vuelve a él.
- **Listado de canales:** quien transmite lleva la marca «En vivo» (viene de `screenSharing`) y un botón «Ver» que entra al canal si hace falta y abre esa transmisión.
- **Limpieza:** al salir, cambiar de canal, ser expulsado o borrarse el canal se detiene la captura (las pistas quedan en `ended` y se apaga el indicador del navegador) y se sueltan las suscripciones.

Un enlace `/invite/<código>` rellena el código en el registro o, con sesión iniciada, acepta la invitación.

## Registro

El registro está cerrado: se necesita un código de invitación. Solo el primer usuario de una instalación vacía puede registrarse sin código.
