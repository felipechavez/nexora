# Despliegue en producción (un VPS)

Stack de `infra/docker-compose.prod.yml`: Caddy (TLS automático y proxy), API, PostgreSQL, Redis, MinIO y LiveKit.
Es independiente del compose de desarrollo.

## Requisitos

- Un VPS Linux con Docker y el plugin de Compose, e IP pública fija.
- Cuatro registros DNS **A** hacia esa IP (los nombres son tuyos; los de abajo son ejemplos):

| Variable | Ejemplo | Uso |
|---|---|---|
| `APP_DOMAIN` | `chat.example.com` | Cliente web y API (mismo origen) |
| `LIVEKIT_DOMAIN` | `lk.example.com` | Señalización de LiveKit (`wss`) |
| `TURN_DOMAIN` | `turn.example.com` | TURN/TLS para redes restrictivas |
| `S3_DOMAIN` | `files.example.com` | URL prefirmadas de los adjuntos (MinIO) |

Los DNS deben resolver antes del primer arranque: Caddy pide los certificados a Let's Encrypt (HTTP-01 por el 80).

## Firewall

Abre solo estos puertos del VPS:

| Puerto | Protocolo | Servicio |
|---|---|---|
| 80 | TCP | Caddy (retos ACME y redirección a HTTPS) |
| 443 | TCP | Caddy: web, API, LiveKit y TURN/TLS (por SNI) |
| 7881 | TCP | LiveKit RTC (alternativa por TCP) |
| 7882 | UDP | LiveKit RTC (medios) |
| 3478 | UDP | TURN/UDP |

El RTC usa **un solo puerto UDP** (7882) en lugar de un rango: así Docker no publica miles de puertos. API,
PostgreSQL, Redis y MinIO no se publican; el rango de relevo de TURN (30000-40000) tampoco hace falta, porque el
par del relevo es el propio LiveKit.

## Configuración

```
cp infra/env.prod.example infra/.env
```

Rellena los dominios y los secretos (`openssl rand -hex 32` para cada uno). `LIVEKIT_API_KEY` debe ser alfanumérica
y `LIVEKIT_API_SECRET` y `JWT_SIGNING_KEY` necesitan 32 caracteres o más. `infra/.env` no se versiona. Cookie segura
y límite de peticiones van fijos a `true` en el compose.

Opcional: `NEXORA_DESKTOP_DIR` (ruta absoluta en el host) es el directorio de las releases de la app de escritorio; ver
«Cliente de escritorio: releases del auto-update». Por defecto, `infra/desktop-releases/` (ignorado por git; Docker lo crea vacío
si no existe).

La subred de Docker es `172.29.240.0/24` (Caddy en `172.29.240.2`, la única IP en la que la API confía para
`X-Forwarded-For`). Si choca con otra red del servidor, cámbiala en el compose.

IP real del cliente (la usa el límite de peticiones por IP): en el 443, layer4 de Caddy decide por SNI. El tráfico
del dominio TURN va a LiveKit sin más. El resto se reenvía por loopback al Caddy HTTP (puerto interno 5443)
anteponiendo PROXY protocol v2 con la IP del cliente, que el Caddy HTTP solo acepta desde `127.0.0.1`. El Caddy HTTP
la escribe en `X-Forwarded-For` y la API, que confía solo en esa IP de Caddy, la aplica antes del limitador. Sin
PROXY protocol, todos los clientes parecerían `127.0.0.1` y compartirían un único contador. El puerto 80 se publica
directamente y ya ve la IP real.

## Despliegue y actualización

```
docker compose -f infra/docker-compose.prod.yml up -d --build      # primer arranque
git pull && docker compose -f infra/docker-compose.prod.yml up -d --build   # actualizar
docker compose -f infra/docker-compose.prod.yml ps
docker compose -f infra/docker-compose.prod.yml logs -f caddy
```

La API aplica las migraciones al arrancar. No uses `down -v` en producción: borra los datos.

## Comprobaciones

- `https://APP_DOMAIN/health` responde `{"status":"healthy"}`.
- `https://APP_DOMAIN/api/livekit/webhook` responde 404 desde fuera (LiveKit lo llama por la red interna).
- Voz: entra a un canal de voz desde dos redes distintas.
- TURN/TLS: `openssl s_client -connect TURN_DOMAIN:443 -servername TURN_DOMAIN` completa el handshake con un
  certificado válido. En una llamada desde una red que bloquee UDP, `chrome://webrtc-internals` debe mostrar
  candidatos `relay` (las credenciales TURN las genera LiveKit al conectar).
- Adjuntos: sube un archivo desde el cliente (comprueba `S3_DOMAIN` y el CORS).

## Logs

Todos los servicios usan el driver `json-file` de Docker con rotación (10 MB x 5 archivos por contenedor, ancla
`x-logging` del compose): los logs no llenan el disco. La API escribe en consola en **JSON**, una línea por evento
(`Timestamp` en UTC, `LogLevel`, `Category`, `Message` y `State` con los argumentos), configurado por variables de
entorno del compose (`Logging__Console__FormatterName=json`). El log de peticiones de Hosting sigue desactivado
porque la URL del hub lleva el JWT; los logs de la API identifican a los usuarios por ID y no incluyen correos,
contraseñas, tokens ni contenido de mensajes.

```
docker compose -f infra/docker-compose.prod.yml logs -f api
docker compose -f infra/docker-compose.prod.yml logs --since 1h api | grep '"LogLevel":"Error"'
docker compose -f infra/docker-compose.prod.yml logs --no-log-prefix api | jq -c 'select(.LogLevel == "Warning" or .LogLevel == "Error")'
```

Al arrancar, el runtime puede escribir alguna línea que no es JSON (p. ej. aviso de `libgssapi_krb5` de Npgsql): ignórala.

## Métricas (perfil `observabilidad`)

La API sirve `/metrics` (formato Prometheus) **solo por el puerto interno 9464** (`Metrics__Enabled`, `Metrics__Port`
y `ASPNETCORE_HTTP_PORTS=8080;9464` en el compose). Ese puerto no se publica y Caddy solo apunta al 8080; además la
API responde 404 a `/metrics` por el 8080 y Caddy lo responde 404 en `APP_DOMAIN`. LiveKit expone el suyo en el
puerto interno 6789 (`prometheus.port`), tampoco publicado. Sin `Metrics__Enabled` la API no expone métricas
(es el valor por defecto fuera de este compose). La API
se niega a arrancar si `Metrics__Port` coincide con un puerto público (`Metrics__PublicPorts`, por defecto `8080`).

Prometheus (retención 15 días o 5 GB) y Grafana no arrancan por defecto. Para activarlos, define
`GRAFANA_ADMIN_PASSWORD` en `infra/.env` (compose no permite exigir una variable solo si el perfil está activo:
si la dejas vacía, el contenedor de Grafana se niega a arrancar) y ejecuta:

```
docker compose -f infra/docker-compose.prod.yml --profile observabilidad up -d
docker compose -f infra/docker-compose.prod.yml --profile observabilidad down      # pararlos (sin -v)
```

Con el perfil activo, los comandos `up`/`down`/`ps`/`logs` del compose deben llevar también `--profile observabilidad`
para incluir a Prometheus y Grafana. Un `up` sin el perfil no los toca; un `down` sin él no los baja.

Prometheus no publica puertos. Grafana solo escucha en `127.0.0.1:3000` del VPS: entra con un túnel SSH y abre
`http://localhost:3000` (usuario `admin`, contraseña `GRAFANA_ADMIN_PASSWORD`). El datasource de Prometheus ya está
provisionado (`infra/grafana/provisioning/`); no hay dashboards incluidos.

`GRAFANA_ADMIN_PASSWORD` solo se aplica al **crear** el volumen `grafana-data` (primer arranque): cambiarla después en
`infra/.env` no cambia la contraseña real. Para cambiarla, ejecuta en el contenedor (la contraseña por stdin, para que
no aparezca en `ps` ni en el historial) y actualiza también `infra/.env` para que no quede desfasada:

```
printf '%s' 'NUEVA_CONTRASEÑA' | docker compose -f infra/docker-compose.prod.yml --profile observabilidad exec -T grafana grafana cli admin reset-admin-password --password-from-stdin
```

```
ssh -L 3000:127.0.0.1:3000 usuario@IP_DEL_VPS
```

Para consultar el estado de los targets sin Grafana:
`docker compose -f infra/docker-compose.prod.yml --profile observabilidad exec prometheus wget -qO- http://127.0.0.1:9090/api/v1/targets`.

Métricas disponibles (el nombre en Prometheus lleva `_` en lugar de `.`; las que dependen de un evento, como el límite de peticiones o SignalR, aparecen tras el primero):

| Origen | Ejemplos |
|---|---|
| API, peticiones HTTP | `http_server_request_duration_seconds` (por método, código y plantilla de ruta), `http_server_active_requests` |
| API, Kestrel y SignalR | `kestrel_active_connections`, `kestrel_connection_duration_seconds`, `signalr_server_active_connections`, `signalr_server_connection_duration_seconds` |
| API, límite de peticiones | `aspnetcore_rate_limiting_requests_total` (resultado y política), `aspnetcore_rate_limiting_active_request_leases` |
| API, runtime de .NET | `dotnet_gc_*`, `dotnet_process_memory_working_set_bytes`, `dotnet_thread_pool_*`, `dotnet_exceptions_total` |
| API, HTTP saliente | `http_client_*` (hacia LiveKit y MinIO; la etiqueta de IP es la del servicio interno, nunca la de un cliente) |
| LiveKit | `livekit_*` (salas, participantes, paquetes, bytes, etc.) |

Las etiquetas no llevan IDs de usuario ni IP de clientes, y la ruta es la plantilla (`/api/servers/{serverId}`), no la URL.

## Copias de seguridad y restauración

Dos scripts de Bash para el VPS (no hay un servicio con cron dentro de Docker): `infra/backup.sh` y
`infra/restore.sh`, con la lógica común en `infra/backup-common.sh`. Activa el bit de ejecución una vez por clon:

```
chmod +x infra/backup.sh infra/restore.sh
```

**Qué se copia.** PostgreSQL (`pg_dump` en formato custom, contiene usuarios, servidores, mensajes y metadatos de
adjuntos) y los objetos del bucket de MinIO `nexora-attachments` (`mc mirror`, con la imagen `pgsty/mc`, un fork de terceros como el servidor MinIO del compose (`pgsty/minio`), porque MinIO dejó de publicar imágenes oficiales; fijada por
versión y digest, ejecutada en la red de Docker del proyecto). **No se copian Redis ni LiveKit**: su estado es
efímero (presencia, conexiones, estado de voz y salas activas) y se reconstruye solo; las claves de LiveKit y los
secretos viven en `infra/.env`, que **sí debes guardar aparte** (gestor de contraseñas o similar): sin él la copia
no sirve de nada. El tipo de contenido de los adjuntos se guarda en la base, no en el objeto, así que el espejo no
pierde nada necesario.

**Dónde quedan.** En `BACKUP_DIR` (por defecto `/var/backups/nexora`, fuera del repositorio; también se puede fijar en
`infra/.env`, ver `infra/env.prod.example`). Cada copia es un directorio con la fecha UTC como nombre
(`AAAAMMDDTHHMMSSZ`) con `postgres.dump` y `minio/<bucket>/...`. Los archivos y directorios de la copia son 600/700 (el script fuerza los permisos tras el espejo de MinIO, que crea 644/755). La copia se
construye en un directorio temporal y se renombra al terminar, así que nunca queda una copia a medias con nombre de
fecha. `BACKUP_RETENTION_DAYS` (por defecto 14) borra al final las copias más antiguas: solo toca los directorios de
`BACKUP_DIR` cuyo nombre sea una fecha, nada más (y los restos `.tmp-*` de copias interrumpidas con más de un día). Copia y restauración comparten un bloqueo (`flock`): no se ejecutan a la vez, así que un cron no copia a mitad de una restauración. El script termina con código distinto de 0 si algo falla.

Los secretos no van en la línea de comandos: PostgreSQL se usa por el socket local del contenedor y las credenciales de
MinIO se pasan a `mc` por variable de entorno. Para las copias, `MINIO_ROOT_USER` y `MINIO_ROOT_PASSWORD` solo pueden
tener letras, números y `. _ ~ -` (lo que da `openssl rand -hex 32`).

**Programarlas.** `crontab -e` del usuario que ejecuta Docker (diario a las 03:15; guarda la salida para revisarla):

```
15 3 * * * cd /ruta/a/nexora && ./infra/backup.sh >> /var/log/nexora-backup.log 2>&1
```

Cron no avisa por sí solo de los fallos: revisa el log o usa un servicio de monitorización de cron (p. ej. un
`|| curl ...` hacia el que prefieras). Para una copia manual, ejecuta `./infra/backup.sh`.

**Sácalas del VPS.** Una copia en el mismo disco no protege de perder el servidor. Sincroniza `BACKUP_DIR` con un
almacenamiento externo (copia off-site) con la herramienta que prefieras, p. ej. `rclone` o `restic`, justo después
del backup. No está implementada aquí. Cifra las copias si el destino no es de confianza: contienen todos los
mensajes y adjuntos.

**Restaurar** (sustituye los datos actuales de PostgreSQL y del bucket, y borra los objetos que no estén en la copia):

```
ls /var/backups/nexora
./infra/restore.sh 20261207T031500Z        # pide escribir "restaurar"; --yes lo omite (uso no interactivo)
```

El argumento es el nombre de la copia o la ruta de su directorio. Pasos del script:

1. Valida la copia (`pg_restore --list` y los directorios de MinIO) **antes de tocar nada**; si falla, no cambia nada y la API sigue en marcha.
2. Restaura PostgreSQL en una base nueva `nexora_restore` (`--single-transaction --exit-on-error`) con la API aún en marcha.
   Si falla, descarta esa base temporal: la original queda intacta.
3. Para la API, copia los objetos al bucket (`mc mirror --remove`) y, en una transacción, cierra conexiones y renombra la base
   actual a `nexora_prev_<AAAAMMDDHHMMSS>` y la restaurada a `nexora`. La base queda **exactamente** como en la copia
   (no sobreviven tablas ni migraciones posteriores a ella).
4. Arranca la API y espera a que esté sana.

Si un paso falla, el mensaje de error indica en qué fase falló, el estado real de PostgreSQL (se consulta; si no se
puede comprobar, lo dice) y si la API está parada. Antes del mirror de MinIO (validación, base temporal, parada de la
API) la base original sigue intacta y se puede arrancar la API
(`docker compose -f infra/docker-compose.prod.yml up -d --wait api`). **Si falla durante o después del mirror de MinIO,
los buckets pueden estar parcialmente sustituidos** (uno espejado con `--remove` y otro no), y la base puede seguir siendo
la original: **no arranques la API tal cual** (vería adjuntos y base de copias distintas). La recuperación correcta es
repetir `restore.sh` con la **misma copia**; es idempotente.

**Recursos.** Hace falta disco para la base temporal más la `nexora_prev_*` (hasta unas 3 veces el tamaño de la base
mientras coexisten las tres). Además, la restauración en la temporal se hace con la API en marcha y compite con ella por
CPU y E/S: ejecútala en horas de poco uso.

La base anterior **se conserva** (`nexora_prev_*`) por seguridad y ocupa disco. Cuando compruebes que todo está bien, bórrala:

```
docker compose -f infra/docker-compose.prod.yml exec -T postgres psql -U nexora -d postgres -c '\l'
docker compose -f infra/docker-compose.prod.yml exec -T postgres psql -U nexora -d postgres -c 'DROP DATABASE "nexora_prev_20261207031700"'
```

Recuperación completa en un servidor nuevo: instala Docker, clona el repositorio, restaura `infra/.env`, copia el
directorio de la copia al nuevo `BACKUP_DIR`, arranca el stack con `docker compose -f infra/docker-compose.prod.yml up -d --build`
(la API crea el esquema y migra a la versión actual en una base vacía) y ejecuta `./infra/restore.sh <copia>`: la base
restaurada, con el esquema de la copia, sustituye por completo a la recién creada (que queda como `nexora_prev_*`), y la
API vuelve a arrancar con su `Database__MigrateOnStartup`, que aplica las migraciones pendientes si la copia es más
antigua que el código.

Probado: ida y vuelta en un stack local (también con una tabla creada después de la copia, que no sobrevive) (usuario, servidor y un objeto de MinIO creados, copia, `down -v` para
destruir los datos, `up`, `restore.sh --yes`; el usuario, el servidor y el objeto reaparecen) y la retención (borra las
copias antiguas y no toca nada fuera de `BACKUP_DIR`). **Repite la prueba en tu VPS** tras desplegar y de vez en cuando:
una copia que nunca se ha restaurado no es una copia.

Variables para probar los scripts con otro stack (no hacen falta en el VPS): `NEXORA_COMPOSE_FILES` (archivos separados
por `:`), `NEXORA_ENV_FILE` y `NEXORA_PROJECT`.

## Content-Security-Policy y Permissions-Policy

Solo en `APP_DOMAIN` (la web; los otros dominios no sirven HTML). Los dominios salen de las mismas variables del
Caddyfile:

```
default-src 'self'; script-src 'self'; style-src 'self';
connect-src 'self' wss://APP_DOMAIN wss://LIVEKIT_DOMAIN https://LIVEKIT_DOMAIN https://S3_DOMAIN;
img-src 'self' https://S3_DOMAIN; worker-src 'self' blob:;
frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'
```

(en la cabecera real va en una sola línea). Por qué cada excepción:

- **Sin `unsafe-inline` ni `unsafe-eval`**: el build emite un único `<script type="module">` y una hoja de estilos
  externos, y la interfaz no usa atributos `style`. Los estilos que `livekit-client` asigna por la API CSSOM
  (`elemento.style.x = ...`) no están sujetos a `style-src`.
- `connect-src`: API y SignalR (mismo origen; `wss://APP_DOMAIN` por los navegadores que no cubren `wss` con `'self'`),
  la señalización de LiveKit (`wss`, y `https` porque `livekit-client` consulta `/rtc/v1/validate` por HTTPS al fallar o
  reintentar la conexión) y MinIO (PUT de las subidas prefirmadas). Los medios viajan por WebRTC (UDP/TCP/TURN), que la
  CSP no controla.
- `img-src`: las imágenes adjuntas se muestran desde MinIO por URL prefirmada. No hacen falta `blob:` ni `data:`.
- Audio y vídeo de la sala se pintan con `MediaStream` (`srcObject`), que no pasa por `media-src`.
- `worker-src 'self'`: el worker del cifrado de extremo a extremo (`livekit-client/e2ee-worker`) lo emite Vite como un
  archivo propio (`/assets/livekit-client.e2ee.worker-*.js`) y se sirve desde el mismo origen. Se comprobó en `dist/` que
  no usa WebAssembly, `eval` ni `new Function`, así que no hace falta `wasm-unsafe-eval` ni `unsafe-eval`. `blob:` no lo
  necesita el cifrado; se conserva por si `livekit-client` crea algún otro worker desde `blob:`.
- Si añades una CDN, fuentes externas o analítica, añade solo ese origen a la directiva que corresponda; no abras `default-src`.

`Permissions-Policy`: micrófono, captura de pantalla y cámara solo para el propio origen (`self`); geolocalización,
pagos, USB, serie, Bluetooth, HID, MIDI y sensores de movimiento desactivados.

Cómo se probó: stack de producción local (dominios `*.localhost` con TLS interno de Caddy) y Chromium con Playwright
escuchando `securitypolicyviolation`: registro, servidor y canales, mensaje por SignalR, subida y visualización de una
imagen adjunta, entrada a un canal de voz de dos usuarios (micrófono falso) y pantalla compartida vista por el otro
usuario. Cero violaciones; un control negativo (script en línea y `fetch` a un origen ajeno) sí se bloquea. Tras cambiar
el cliente web, repite esa comprobación: una violación aparece en la consola del navegador (`Refused to ...`).

### Cliente de escritorio (`desktop/`)

La app de escritorio (Tauri v2) carga esta misma web. En Windows su puente nativo llama a `http://ipc.localhost/<comando>` con `fetch`;
esa URL **no** está en `connect-src` y no se ha añadido. Comprobado con esta misma CSP en la ventana de escritorio: el primer `fetch` se
bloquea (una violación en la consola, `Fetch API cannot load http://ipc.localhost/...`) y Tauri pasa solo a `postMessage`, que la CSP no
controla; `window.__TAURI__` (lo inyecta el motor, no la página) sigue disponible y todas las llamadas funcionan. Por eso no se
amplía la política de todos los navegadores por un aviso en la consola del escritorio. Si se quisiera evitar, la opción mínima sería
añadir `http://ipc.localhost` a `connect-src` (efecto: cualquier navegador podría conectarse a `ipc.localhost`, que resuelve al
equipo local); no se recomienda salvo que el aviso moleste.

### Cliente de escritorio: releases del auto-update

La app de escritorio comprueba `https://APP_DOMAIN/desktop/latest.json` (la URL sale de `NEXORA_APP_URL` al compilarla) y descarga
el instalador firmado que ese archivo indica. Caddy sirve `/desktop/*` desde `/srv/desktop`, que es el directorio del host
`NEXORA_DESKTOP_DIR` montado **de solo lectura** (`infra/docker-compose.prod.yml`; el contenedor nunca escribe ahí):

- `/desktop/latest.json`: `Cache-Control: no-cache` (el updater debe ver siempre la última versión).
- Cualquier otro archivo existente (`Nexora_<versión>_x64-setup.exe` y su `.sig`): `public, max-age=31536000, immutable`; el nombre
  lleva la versión y no se reescribe. Un archivo que no existe da 404 sin cabecera de caché.
- Sin listado de directorio (`/desktop/` y `/desktop` dan 404) y sin alternativa SPA: el bloque `handle @desktop` va antes del
  `handle` de la web y es independiente, así que no choca con `/assets/*` ni con las rutas del cliente. Los archivos ocultos
  (`.*`) no se sirven.
- La CSP y el resto de cabeceras de seguridad se aplican igual (el updater lo descarga el lado nativo, no la página).

Publicar una versión: copia al directorio el instalador (el `.sig` es opcional: la firma va en `latest.json`) y, **al final**, `latest.json`. No hace falta reiniciar nada. El
procedimiento completo (generar la clave de firma, compilar y firmar, generar `latest.json`) está en
[../desktop/README.md](../desktop/README.md#publicar-una-versión-auto-update). Resumen de lo que importa al operar:

- La clave **privada** de firma nunca vive en el servidor ni en el repositorio: se firma en la máquina de compilación. Al servidor solo
  llegan archivos ya firmados. Quien pueda escribir en `NEXORA_DESKTOP_DIR` no puede hacer que se instale nada sin esa clave (la
  app verifica la firma con la clave pública fijada al compilar y que la versión firmada sea la anunciada), pero sí puede
  impedir actualizaciones: restringe el acceso a ese directorio.
- **Perder la clave privada impide actualizar las instalaciones existentes** (solo aceptan paquetes firmados con la pública con la
  que se compilaron): guárdala con copia de seguridad fuera del repositorio y del servidor.
- Los archivos de `desktop-releases/` no entran en las copias de `infra/backup.sh` (son regenerables desde la compilación; guarda
  los instaladores si quieres poder volver a publicar una versión concreta).

Cómo se comprobó: stack de producción local con dominios `*.localhost`: `latest.json` con `no-cache`, instalador de prueba con caché
larga, 404 sin listado en `/desktop/`, y el SPA y `/assets/*` intactos.

## Pendiente (partes siguientes de la Fase 6)

Nada anotado por ahora.
