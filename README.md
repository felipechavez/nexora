# Nexora

Aplicación tipo Discord para una comunidad privada: chat de texto, voz y pantalla compartida. Arquitectura y fases en [plan-arquitectura-y-fases.md](plan-arquitectura-y-fases.md).

Estado: Fases 1 y 2 completas (API, infraestructura y cliente web con chat) y Fase 3 completa: backend (voz con LiveKit: tokens, estado visible por webhooks y revocación) y cliente web de voz. La pantalla compartida (Fase 4) también está completa en backend y cliente web. La Fase 6 (producción) está hecha: despliegue en un VPS con Caddy (TLS automático y TURN/TLS en 443), forwarded headers y logs JSON por configuración, métricas Prometheus/Grafana y copias de seguridad con restauración; guía en [infra/PRODUCCION.md](infra/PRODUCCION.md). Fase 6: CSP y CI hechos (CI en `.github/workflows/ci.yml`: build/test de la API, build/lint/test de web, escáner de fugas, tests de hooks y build de imágenes; sin e2e) y moderación hecha en backend y en el cliente web (vetar, vetados, registro y silencio, desconexión y corte de pantalla en la voz); cifrado de extremo a extremo de la voz y la pantalla hecho (contraseña por canal, ver «Cifrado de extremo a extremo»); bots descartados por el usuario. Fase 5 (escritorio): la app de Tauri v2 está hecha (`desktop/`: push-to-talk global, bandeja, notificaciones nativas, inicio con Windows; ver «Escritorio»); falta el auto-update.

## Requisitos

- .NET SDK 10
- Docker (compose v2)
- Node 22 (cliente web y hooks de git)
- Rust estable y las herramientas de compilación de Windows (solo para `desktop/`)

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
| `GET /api/servers/{serverId}/voice` | Estado inicial: `[{channelId, version, participants: [{userId, displayName, selfMute, selfDeaf, screenSharing, serverMuted}]}]`, uno por cada canal de voz, con los participantes por orden de entrada. `screenSharing` es true mientras el participante tiene publicada una pista de pantalla (para marcar «En vivo» en el listado de canales aunque no estés en la llamada). |
| `PUT /api/servers/{serverId}/voice/me` | `{selfMute, selfDeaf}` (ambos obligatorios). 204; 409 si el usuario no está en un canal de voz de ese servidor. Ensordecerse implica silenciarse. Es la señal visible para los demás: silenciar la pista es cosa del cliente. |
| Evento SignalR `VoiceStateChanged` | `{serverId, channelId, version, participants}`: estado completo del canal tras cada cambio (cada participante lleva `screenSharing` y `serverMuted`). El cliente descarta los eventos con `version` menor o igual a la que ya tiene del canal. Ver `RealtimeEvents.cs`. |
| `POST /api/livekit/webhook` | Solo para LiveKit (anónimo, pero exige la firma: cabecera `Authorization` con un JWT firmado con la clave de la API que incluye el sha256 del cuerpo; sin firma o manipulado, 401). Procesa `participant_joined`, `participant_left`, `room_finished` y, solo cuando la fuente es `SCREEN_SHARE`, `track_published` y `track_unpublished` (marcan o quitan `screenSharing`, con el mismo control de versiones y atómico en Redis; un `track_unpublished` de una pista anterior no apaga la nueva, y al salir el participante vuelve a false). La reconciliación periódica corrige `screenSharing` con las pistas reales de `ListParticipants`. LiveKit envía estos webhooks sin configuración adicional (`infra/` no cambia). En producción no es accesible desde fuera (ver [infra/PRODUCCION.md](infra/PRODUCCION.md)). |

## Cifrado de extremo a extremo (voz y pantalla)

Los canales de voz pueden ser **e2ee**: el cliente cifra el audio y la pantalla con una clave que sale de una **contraseña por canal** que los participantes acuerdan fuera de la aplicación. Ni la API ni LiveKit la conocen nunca: no se envía, no se guarda, no va en el token ni en metadatos y no se registra en logs (LiveKit solo reenvía paquetes cifrados).

| Qué | Contrato |
|---|---|
| `POST /api/servers/{serverId}/channels` | Admin u Owner. Acepta `e2ee` (bool, por defecto `false`). 400 (`errors.e2ee`) si es `true` en un canal de texto. |
| `PATCH /api/servers/{serverId}/channels/{channelId}` | Admin u Owner. Acepta `e2ee`; 400 si el canal es de texto. **Si el valor cambia, se cierra la sala del canal** (outbox `VoiceCleanups` con `Force`, el mismo mecanismo fiable que el borrado de canal): todos los conectados se desconectan, el estado de voz queda vacío y vuelven a entrar con el modo correcto. Renombrar o repetir el mismo valor no desconecta a nadie. |
| `ChannelResponse` y eventos `ChannelCreated`/`ChannelUpdated` | Añaden `e2ee: bool` (siempre `false` en canales de texto). Es lo único que guarda el servidor (columna `Channels.E2ee`). |
| `POST .../voice/token` | No pide nada del cifrado. La respuesta añade `e2ee` (bool, el modo actual del canal); no lleva ni la contraseña ni nada derivado de ella. |

**Limitaciones (importan).**
- **El servidor no puede imponer ni verificar el cifrado de los medios.** Solo guarda el indicador `e2ee`. La garantía la da el cliente: el cliente oficial se niega a publicar micrófono o pantalla si el cifrado local no está activo (lo activa antes de publicar y vuelve a comprobar cada pista publicada). Un cliente modificado o ajeno podría publicar sin cifrar en un canal e2ee; el cliente oficial lo avisa («X emite sin cifrar») pero no puede impedirlo.
- **La contraseña no se puede recuperar.** Si se pierde hay que acordar otra y cambiarla entre todos. Con una contraseña distinta no se oye ni se ve a los demás (ni ellos a ti) y la aplicación lo indica.
- Los metadatos siguen siendo visibles para el servidor: quién está en la sala, silencios, si alguien comparte pantalla y cuándo. Solo el contenido de los medios va cifrado.
- La clave se deriva en el cliente con PBKDF2-SHA256 (600 000 iteraciones, unos 100 ms en Chromium y fuera del hilo principal) y una sal por canal, y la librería aplica HKDF sobre el resultado; una contraseña débil sigue siendo adivinable por fuerza bruta por quien capture el tráfico cifrado. El cliente exige 10 caracteres como mínimo; usa una frase larga.
- Hace falta un navegador con `RTCRtpScriptTransform` o flujos codificados insertables (Chrome, Edge, Firefox y Safari recientes). Si no lo admite, el cliente no deja entrar a canales e2ee y lo explica; los canales normales siguen funcionando.
- El token de voz (`POST .../voice/token`) devuelve también `e2ee`, el modo del canal en ese instante (un booleano público, nunca la contraseña). Si no coincide con el que el cliente creía (lista desactualizada o cambio reciente), el cliente oficial no se conecta ni publica nada, avisa de que el modo cambió y el reintento usa el del servidor. Un cliente ajeno puede ignorarlo.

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

**Producción (Fase 6).** `infra/docker-compose.prod.yml` (con `infra/livekit.prod.yaml`, `infra/Caddyfile` y `infra/env.prod.example`) resuelve `wss://` con TLS, la IP pública de los medios, TURN/TLS en 443 y el webhook solo interno. Pasos, firewall, métricas y copias de seguridad en [infra/PRODUCCION.md](infra/PRODUCCION.md).

## Moderación básica (backend)

Modera quien es Admin u Owner del servidor, con la jerarquía de la expulsión: un Admin solo modera a un Member, el Owner a todos, y nadie al Owner ni a sí mismo. Comunes a todas las rutas: 401 sin sesión; 404 si quien llama no es miembro; 403 si es Member o si la jerarquía no lo permite; 400 si el objetivo es uno mismo (también al levantar un veto o un silencio). Cada acción se anota en el registro de moderación en la misma transacción que la acción (solo IDs: nunca el contenido de un mensaje ni texto libre).

| Qué | Contrato |
|---|---|
| `PUT /api/servers/{serverId}/bans/{userId}` | Veta al usuario (el usuario debe existir: 404). Si es miembro, lo expulsa con la misma lógica que `DELETE members/{userId}` (membresía, revocación y salida de voz en una transacción) y se aplica la jerarquía; si no lo es, solo queda vetado. 204; idempotente (repetir no vuelve a registrar). Mientras exista el veto, aceptar una invitación de ese servidor da 403 **antes** de consumir un uso. El veto no afecta a un registro nuevo con código de invitación (el usuario creado en ese momento no puede estar vetado). Límite: el de editar mensajes (20 por 10 s y usuario). |
| `DELETE /api/servers/{serverId}/bans/{userId}` | Levanta el veto; no vuelve a añadir al usuario al servidor (necesitará una invitación). 204; idempotente. Solo exige Admin u Owner. |
| `GET /api/servers/{serverId}/bans` | `[{userId, displayName, createdAt}]`, del más reciente al más antiguo. |
| Evento SignalR `MemberLeft` | Ahora `{serverId, userId, banned}`. Al resto del grupo siempre `banned: false`; el expulsado recibe además el suyo con `banned: true` si fue un veto (para distinguir «expulsado» de «vetado»). |
| `PUT /api/servers/{serverId}/voice/mutes/{userId}` | Silencio de servidor, **persistente** (tabla `VoiceMutes`): el objetivo debe ser miembro (404). 204; idempotente. Mientras exista: los tokens nuevos no incluyen `microphone` en `canPublishSources`; si está conectado, se le quita el permiso en LiveKit en vivo (UpdateParticipant, y se silencian sus pistas de micrófono publicadas); `serverMuted` pasa a true en el estado de voz (`GET voice` y `VoiceStateChanged`) y se conserva al reconectar (se deriva de la tabla). Si entra con un token emitido antes del silencio, el webhook `participant_joined` se lo aplica. Un PUT repetido reaplica el permiso en vivo. Límite: `voice-state` (120 por minuto). |
| `DELETE /api/servers/{serverId}/voice/mutes/{userId}` | Quita el silencio y restaura el permiso de micrófono en vivo. 204; idempotente. Se puede quitar aunque el usuario ya no sea miembro (el silencio se conserva al salir del servidor). |
| `POST /api/servers/{serverId}/voice/{userId}/disconnect` | Saca al usuario de las salas de voz del servidor por la outbox (`VoiceCleanups`, forzada: se aplica aunque siga siendo miembro y con su token vigente) para que sea fiable aunque LiveKit tarde. Puede volver a entrar pidiendo un token. 204; 409 si no está en un canal de voz. |
| `POST /api/servers/{serverId}/voice/{userId}/stop-screen` | Quita en vivo `screen_share` y `screen_share_audio` de sus permisos en LiveKit hasta que pida otro token (que vuelve a incluirlos); `screenSharing` se actualiza por los webhooks de pistas. 204; 409 si no está en un canal de voz; 502 si LiveKit no responde (no hay estado persistido que lo reaplique: se repite la acción). |
| `GET /api/servers/{serverId}/moderation-log?before={id}&limit={n}` | Solo Admin u Owner. `{items: [{id, action, actorId, actorName, targetUserId, targetName, messageId, channelId, createdAt}], hasMore}`, de la más nueva a la más antigua, paginado por cursor como el historial de mensajes (`before` = `id` de la última entrada; `limit` 1-100, 50 por defecto). `action`: `Kick`, `Ban`, `Unban`, `DeleteMessage` (solo cuando quien borra no es el autor: `targetUserId` es el autor), `VoiceMute`, `VoiceUnmute`, `VoiceDisconnect`, `VoiceStopScreen`. Se borra en cascada con el servidor. |

**Si LiveKit falla al aplicar en vivo** un silencio, lo persistido manda: la petición responde 204 igualmente y el permiso se reaplica en el webhook `participant_joined` y en la reconciliación periódica (que compara el permiso real de cada participante con la tabla). El borrar mensajes ajenos ya existía (`DELETE .../messages/{messageId}`, autor o Admin+); ahora solo añade la entrada del registro.

## Perfil y cuenta

Todas las rutas exigen sesión (401 sin ella). Una contraseña actual errónea siempre da 400 (nunca 401, que el cliente tomaría por sesión caducada), suma un fallo de Identity y, al quinto, bloquea la cuenta; con la cuenta bloqueada se responde el mismo 400. Solo cuenta como fallo la contraseña actual errónea: un correo no válido, una contraseña nueva fuera de política o una confirmación distinta de `ELIMINAR` dan 400 sin sumar. Ni los correos ni las contraseñas se registran en logs.

| Qué | Contrato |
|---|---|
| `PATCH /api/me` | `{displayName}` (1-32 caracteres). 200 `UserResponse`; 400 con `errors.displayName`. |
| `PUT /api/me/email` | `{email, currentPassword}`. 200 `UserResponse`; 400 (correo no válido en `errors.email`, o contraseña errónea / cuenta bloqueada); 409 genérico si el correo ya está registrado. |
| `POST /api/auth/password` | `{currentPassword, newPassword}`. 200 `AuthResponse` con un access token nuevo; 400 (contraseña actual errónea o `errors.newPassword` si incumple la política). Rota el `SecurityStamp`, revoca las demás sesiones (la actual conserva su cookie; sin cookie o familia activa se revocan todas y se crea una nueva) y cierra las conexiones de SignalR. |
| `POST /api/auth/logout-all` | 204. Revoca todas las sesiones (la actual incluida), borra la cookie de refresh y cierra SignalR. |
| `POST /api/auth/delete-account` | `{password, confirmation}` (`confirmation` debe ser `ELIMINAR`). 204; 400 (contraseña errónea o `errors.confirmation`); 409 con `servers: [{id, name}]` si es Owner de algún servidor (no se modifica nada). Anonimiza la cuenta (correo, nombre de usuario, hash y teléfono a nulo; nombre «Usuario eliminado»), la saca de sus servidores y voz, borra sus sesiones y encola su avatar para borrarlo; sus mensajes se conservan. El correo queda libre (volver a registrarlo exige invitación, como cualquier alta). |
| `PUT /api/me/avatar` | Cuerpo: la imagen sin envolver (no multipart) con su `Content-Type`. PNG, JPEG o WebP de hasta 512 KB (`Avatars__MaxSizeBytes`); el tipo se comprueba por bytes mágicos. 200 `UserResponse`; 400 (tipo no admitido como GIF o SVG, bytes que no coinciden o cuerpo vacío); 413 si pasa del máximo. Clave `avatars/{userId:N}/{avatarId:N}` (GUID sin guiones) con un `avatarId` nuevo en cada subida; el anterior se encola para borrarlo. |
| `DELETE /api/me/avatar` | 200 `UserResponse` con `avatarId: null`; encola la clave. |
| `GET /api/users/{id}/avatar` | `{url, expiresAt}` con una URL S3 prefirmada (`Avatars__DownloadUrlMinutes`, 60). Solo para uno mismo o compañeros de servidor; 404 para extraños, si no hay avatar o la cuenta está borrada (sin distinguir los casos). |
| Evento SignalR `UserUpdated` | `{userId, displayName, avatarId}` (sin correo). Lo emiten el cambio de nombre, el avatar y el borrado de cuenta; llega a los grupos de todos los servidores del usuario y, si no tiene ninguno, a sus propias conexiones. |

`UserResponse`, `MemberResponse` y `MemberJoined` incluyen `avatarId` (`null` sin avatar); ninguna respuesta expone el tipo de contenido, la clave de objeto, `deletedAt` ni el `SecurityStamp`.

**Política de límite `account`.** Contraseña, correo, cierre de sesiones, borrado y avatar (`PUT`/`DELETE`) comparten un límite por usuario de 10 peticiones por 60 s (`RateLimiting__AccountPermitLimit` y `RateLimiting__AccountWindowSeconds`); la 11.ª da 429. El `GET` del avatar no lo usa. Se desactiva con `RateLimiting__Enabled=false` (solo local y pruebas).

**Claim `sst` y validación del JWT.** El access token lleva `sst` (hash del `SecurityStamp`) y, en cada petición, la API lo compara con la base de datos: si falta, no coincide o la cuenta está borrada, responde 401. Por eso cambiar la contraseña, cerrar todas las sesiones o borrar la cuenta invalidan al instante los access tokens anteriores, y SignalR cierra las conexiones de la instancia local en el acto y las de otras instancias en la siguiente reconciliación. El refresh de una cuenta borrada falla.

**Migraciones.** `dotnet-ef` está fijado en `dotnet-tools.json` (raíz): `dotnet tool restore` y después, por ejemplo, `dotnet ef migrations add <Nombre> --project api/src/Nexora.Api`.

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

Opcionales de producción (desactivados por defecto; el compose de producción ya los cablea): `ForwardedHeaders__Enabled`, `ForwardedHeaders__KnownProxies__0` y `ForwardedHeaders__KnownNetworks__0` (proxy de confianza para la IP real del cliente), `Metrics__Enabled`, `Metrics__Port` (9464, puerto interno; la API no arranca si coincide con uno de `Metrics__PublicPorts`, por defecto 8080) y `Logging__Console__FormatterName=json` (logs JSON).

```
dotnet run --project api/src/Nexora.Api
```

## Pruebas

```
dotnet test api/Nexora.slnx
```

Las pruebas usan TUnit sobre Microsoft.Testing.Platform, activado por el `global.json` de la raíz (lanza `dotnet test` desde el repositorio). Para ejecutar una sola clase: `dotnet test api/Nexora.slnx --treenode-filter "/*/*/<Clase>/*"`.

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

**Moderación (cliente web).** Quien es Admin u Owner ve, con las mismas reglas de jerarquía que la API (que decide en última instancia), los botones «Expulsar» y «Vetar» en la lista de miembros (con diálogo de confirmación que, si la API rechaza la acción, muestra el motivo), y en cada participante de un canal de voz «Silenciar en el servidor»/«Quitar silencio», «Desconectar» y, si comparte pantalla, «Cortar pantalla». El silencio de servidor se muestra con su propio icono y deshabilita el micrófono del afectado con una explicación; si le cortan la pantalla o lo desconectan, lo ve en el panel de voz. En Ajustes del servidor, los Admin+ tienen la lista de vetados (con «Levantar veto») y el registro de moderación paginado. Los textos de error distinguen jerarquía, red y permisos. Pruebas: `e2e/moderacion.spec.ts`.

**Cifrado de extremo a extremo (cliente web).** Código en `web/src/voice/e2ee.ts`, `PasswordDialog.tsx` y `controller.ts`.
- Un canal e2ee se marca con un candado en la lista. Al entrar, un diálogo pide la contraseña (campo `password` con `autocomplete="new-password"`, sin `<form>` ni envío nativo —Enter envía desde el campo— y con marcas para que los gestores de contraseñas no la guarden; mínimo 10 caracteres, con aviso de que no se puede recuperar). Solo vive en memoria del controlador de voz de esa pestaña: nunca en `localStorage`/`sessionStorage`, ni en el estado de React, ni en la consola, ni en ninguna petición. Se conserva mientras la sesión se reconecta o se reintenta («Volver a entrar») y se olvida al desconectarte tú, al cambiar de canal, al perder el acceso y al cerrar sesión o recargar.
- API de `livekit-client` usada: `ExternalE2EEKeyProvider({ ratchetSalt, ratchetWindowSize: 0 })` + `setKey(secreto)`, donde el secreto son 256 bits derivados con `crypto.subtle` (PBKDF2-SHA256, 600 000 iteraciones, sal por canal); `new Room({ e2ee: { keyProvider, worker } })` con `worker = new Worker(new URL("livekit-client/e2ee-worker", import.meta.url), { type: "module" })`; `room.setE2EEEnabled(true)` tras conectar y antes de publicar; `isE2EESupported()`; eventos `RoomEvent.ParticipantEncryptionStatusChanged` y `RoomEvent.EncryptionError`. Al recibir un `ArrayBuffer`, `setKey` aplica HKDF con `ratchetSalt` como sal (verificado en `node_modules`); tanto el PBKDF2 propio como el HKDF usan `nexora-e2ee-v1:<id del canal>`: la misma contraseña en dos canales da claves distintas (hay una prueba que lo comprueba cifrando con ambas).
- Si el navegador no lo admite, no se entra al canal e2ee y se explica. Si el cifrado no queda activo tras conectar, se sale sin publicar nada. El micrófono y la pantalla no se publican si `localParticipant.isE2EEEnabled` es falso, y una pista propia que no conste cifrada se retira.
- Indicadores: candado en el canal, en el panel de voz y por participante (cifrado / «emite sin cifrar: se ignora» / aviso de descifrado). En un canal e2ee el cliente no se suscribe a las pistas ajenas que no consten cifradas y descarta las que lleguen. Solo los errores de clave del worker (`InvalidKey`, `MissingKey`) activan el aviso de descifrado; el aviso se limpia al resuscribirse al micrófono de esa persona (si sigue mal, el error reaparece), al irse ella o al reentrar tú. Si no se puede descifrar a alguien: «No se puede descifrar a X: ¿contraseña distinta?» con el botón «Reintroducir contraseña» (vuelve a entrar con la nueva).
- Pantalla compartida: el cifrado cubre todas las pistas; simulcast y la suscripción manual funcionan igual (probado en `e2e/e2ee.spec.ts`).
- Si un administrador cambia el modo del canal con la llamada activa, la sesión se cierra con un aviso y «Volver a entrar» pide la contraseña si ahora es e2ee.
- Crear/editar canal: casilla «Cifrado de extremo a extremo (los participantes necesitan una contraseña compartida)», solo en canales de voz y solo para Admin+; al cambiarla en un canal existente se avisa de que se desconectará a quienes estén dentro.
- CSP: el worker de cifrado es un archivo del build servido desde `'self'` (sin `wasm-unsafe-eval` ni `unsafe-eval`); ver [infra/PRODUCCION.md](infra/PRODUCCION.md).

Un enlace `/invite/<código>` rellena el código en el registro o, con sesión iniciada, acepta la invitación.

## Escritorio

`desktop/` es la app de escritorio (Tauri v2, Windows): una ventana que **carga la web remota** (`https://APP_DOMAIN`; la URL se fija al compilar con `NEXORA_APP_URL`) y añade push-to-talk con atajo global, bandeja del sistema, notificaciones nativas (menciones, sin el texto del mensaje), inicio con Windows y una sola instancia. El puente con la web está en `web/src/desktop/` (sin dependencias; en el navegador no hace nada) y sus ajustes aparecen en la página de ajustes solo en escritorio. Se actualiza sola con el updater oficial de Tauri (paquetes firmados que Caddy sirve en `https://APP_DOMAIN/desktop/`; la web muestra un aviso y el menú de la bandeja ofrece «Actualizar y reiniciar»). La IPC solo se permite al origen exacto de la web y con los permisos mínimos. Comandos, seguridad, limitaciones y lista de comprobación manual en [desktop/README.md](desktop/README.md); la CSP en [infra/PRODUCCION.md](infra/PRODUCCION.md).

```
cd desktop
npm ci
npm run dev      # con la API del compose y el `npm run dev` de web/ levantados
# instalador NSIS firmado (clave de firma y pública por entorno, nunca en el repositorio; ver desktop/README.md)
NEXORA_APP_URL=https://app.example.com NEXORA_UPDATER_PUBKEY=<contenido del .pub> TAURI_SIGNING_PRIVATE_KEY=<ruta de la privada> npm run build
```

El CI (`.github/workflows/ci.yml`) tiene un job `desktop` en `windows-latest` que ejecuta `cargo fmt --check`, `cargo clippy --all-targets --locked -- -D warnings` y `cargo test --locked` en `desktop/src-tauri` (con caché de Cargo por `Cargo.lock`) y las pruebas del script de publicación; no construye el instalador. Publicar una versión: [desktop/README.md](desktop/README.md#publicar-una-versión-auto-update) y [infra/PRODUCCION.md](infra/PRODUCCION.md).

## Registro

El registro está cerrado: se necesita un código de invitación. Solo el primer usuario de una instalación vacía puede registrarse sin código.
