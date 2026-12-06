# Nexora

Aplicación tipo Discord para una comunidad privada: chat de texto, voz y pantalla compartida. Arquitectura y fases en [plan-arquitectura-y-fases.md](plan-arquitectura-y-fases.md).

Estado: Fase 1 (API, infraestructura y cliente web) y backend de la Fase 2 (mensajes, SignalR, presencia, adjuntos en S3/MinIO y no leídos). El cliente web del chat, la voz y la pantalla compartida llegan después.

## Requisitos

- .NET SDK 10
- Docker (compose v2)
- Node 22 (cliente web y hooks de git)

## Infraestructura local

```
cp infra/.env.example infra/.env     # rellena los secretos; el archivo no se versiona
docker compose -f infra/docker-compose.yml up -d --build
```

Levanta la API (http://127.0.0.1:8080), PostgreSQL, Redis (puerto 6380), MinIO (9000/9001) y LiveKit (7880/7881 TCP, 7882 UDP). Todos los puertos escuchan solo en 127.0.0.1. Comprobación: `curl http://127.0.0.1:8080/health`.

Para parar y borrar los datos: `docker compose -f infra/docker-compose.yml down -v`.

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

Usan PostgreSQL, Redis y MinIO reales con Testcontainers (las mismas imágenes que el compose), así que Docker debe estar en marcha.

## Cliente web

React + TypeScript (Vite), con React Router y CSS propio. Cubre la Fase 1: registro e inicio de sesión, servidores, canales (los de voz solo se listan), invitaciones, miembros y roles. El chat llega en la Fase 2.

```
cd web
npm ci
npm run dev        # http://localhost:5173
```

En desarrollo, Vite hace de proxy de `/api` y `/health` hacia la API (por defecto `http://localhost:8080`), así que es el mismo origen y no hace falta CORS. Para otro destino: `cp .env.example .env.local` y cambia `VITE_API_TARGET`.

El access token vive solo en memoria; la sesión se restaura con la cookie HttpOnly de refresh. Los refresh se serializan (una sola petición en vuelo por pestaña y `navigator.locks` entre pestañas) porque la API trata dos refresh simultáneos con la misma cookie como reutilización y revoca la sesión.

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

Un enlace `/invite/<código>` rellena el código en el registro o, con sesión iniciada, acepta la invitación.

## Registro

El registro está cerrado: se necesita un código de invitación. Solo el primer usuario de una instalación vacía puede registrarse sin código.
