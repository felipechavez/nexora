# Nexora

Aplicación tipo Discord para una comunidad privada: chat de texto, voz y pantalla compartida. Arquitectura y fases en [plan-arquitectura-y-fases.md](plan-arquitectura-y-fases.md).

Estado: Fase 1 (API, infraestructura y cliente web). El chat, la voz y la pantalla compartida llegan en fases posteriores.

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

Necesita PostgreSQL accesible y estas variables de entorno (la clave de firma debe tener 32 bytes o más):

```
ConnectionStrings__Default=<cadena de conexión de Npgsql>
Jwt__SigningKey=<secreto aleatorio>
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

Usan PostgreSQL real con Testcontainers, así que Docker debe estar en marcha.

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

Pruebas E2E (Playwright, solo Chromium) contra la API real: antes hay que levantarla con `docker compose -f infra/docker-compose.yml up -d --build`, con `AUTH_COOKIE_SECURE=false` en `infra/.env` (el cliente corre en HTTP local). Con la primera ejecución sobre una base vacía se crea un usuario base (guardado en `web/e2e/.auth/`, ignorado por git); si la base ya tiene usuarios, define `E2E_BASE_EMAIL` y `E2E_BASE_PASSWORD` o reinicia con `down -v`. Tras un `down -v`, el setup detecta que `base.json` quedó obsoleto y crea otro usuario base si la base está vacía; si no puede, indica borrar `web/e2e/.auth/`. Una vez, `npx playwright install chromium`.

```
npm run test:e2e      # también guarda capturas en web/e2e-capturas/
npm run test:e2e:ui
```

Un enlace `/invite/<código>` rellena el código en el registro o, con sesión iniciada, acepta la invitación.

## Registro

El registro está cerrado: se necesita un código de invitación. Solo el primer usuario de una instalación vacía puede registrarse sin código.
