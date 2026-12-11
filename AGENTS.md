# Nexora

Aplicación tipo Discord: chat de texto, voz y pantalla compartida.

**Estado:** Fase 1 completada en `api/` e `infra/` (auth, servidores, canales, miembros, invitaciones, compose local), Fase 2 completa (backend en `api/`: mensajes, SignalR con backplane de Redis, presencia, adjuntos en MinIO por S3 y no leídos; cliente de chat en `web/`) y Fase 3 (voz) completa: backend en `api/` e `infra/` (tokens de LiveKit, webhooks firmados, estado de voz en Redis con `VoiceStateChanged`, revocación por RoomService con outbox y reconciliación) y `web/` ya tiene el cliente de voz (`web/src/voice/`: sala de LiveKit con `livekit-client`, estado por servidor, panel de voz y dispositivos); la Fase 4 (pantalla compartida) está completa: token con `screen_share` y `screen_share_audio`, `screenSharing` en el estado de voz (webhooks de pistas y reconciliación) y en `web/src/voice/` publicación con simulcast, suscripción manual solo al mirar, vista de transmisiones y pantalla completa (la cámara no se implementa); la Fase 6 (producción) está hecha en `infra/` y `api/`: despliegue en un VPS con Caddy (TLS automático y TURN/TLS en 443), forwarded headers y logs JSON por configuración, métricas Prometheus/Grafana en puerto interno y copias de seguridad con restauración (guía en [infra/PRODUCCION.md](infra/PRODUCCION.md)); de la Fase 6, CSP y CI están hechos (CI en `.github/workflows/ci.yml`; sin e2e), la moderación está hecha en backend y en el cliente web (`web/src/moderation/`, vetos, registro y acciones de voz), el cifrado de extremo a extremo de la voz y la pantalla está hecho (indicador `e2ee` por canal de voz y contraseña por canal solo en el cliente, en `web/src/voice/e2ee.ts`; el servidor no puede verificar el cifrado) y los bots los descartó el usuario; el perfil y la cuenta están hechos (configuración de usuario en `web/src/account/`: nombre, avatar PNG/JPEG/WebP, correo, contraseña, cierre de todas las sesiones y borrado de cuenta por anonimización, con invalidación de sesiones por el claim `sst`; detalle en el README); queda además la Fase 5 (escritorio). El contrato de voz está en el README. La Fase 5 (escritorio) está en curso: la parte A (app Tauri v2 en `desktop/`, que carga la web remota; push-to-talk global, bandeja, notificaciones nativas, inicio con Windows y una sola instancia, con el puente en `web/src/desktop/`) está hecha; la parte B (auto-update con el updater oficial de Tauri: comprobación en Rust, paquetes firmados con una clave que **nunca** entra en el repositorio y que sirve Caddy en `/desktop/` desde `NEXORA_DESKTOP_DIR`, y retoques de la revisión de la parte A) está hecha; falta la lista de comprobación manual de `desktop/README.md` (instalación real y actualización de extremo a extremo). Perder la clave privada de firma impide actualizar las instalaciones existentes. La arquitectura y las fases están en [plan-arquitectura-y-fases.md](plan-arquitectura-y-fases.md); léelo antes de proponer diseño o dependencias.

## Arquitectura prevista

| Carpeta | Contenido |
|---|---|
| `api/` | ASP.NET Core + SignalR: auth, servidores, canales, mensajes, permisos |
| `web/` | Cliente web en TypeScript + SDK JS de LiveKit (`livekit-client`) |
| `infra/` | docker-compose: API, base de datos, Redis, MinIO, LiveKit |
| `desktop/` | Tauri v2: ventana que carga la web remota y aporta lo nativo (Rust en `desktop/src-tauri/`) |

- Los medios (voz, video, pantalla) pasan siempre por LiveKit; no se implementa WebRTC propio.
- El backend valida los permisos del canal y emite el token de LiveKit. El cliente nunca recibe la clave secreta.
- Orden: web primero (texto → voz → pantalla); escritorio después.

**Decidido:** PostgreSQL, React (Vite + TypeScript), comunidad privada (grupo cerrado, roles simples) y app de escritorio con Tauri.

## Git: solo lectura

Los agentes **no pueden hacer commit ni push**. Esos comandos los ejecuta siempre el usuario.

- Permitido: `git status`, `git diff`, `git log`, `git show`, `git blame`.
- Bloqueado: `commit`, `push` y lo que crea commits o mueve referencias por otra vía (`merge`, `rebase`, `cherry-pick`, `revert`, `am`, `pull`, etc.).
- Si un comando se bloquea, no busques un rodeo (alias, scripts, otra shell). Entrega el comando al usuario.
- Para preparar un commit, el usuario ejecuta `/commit`, que solo muestra los comandos.
- Los mensajes de commit que se entregan al usuario (al terminar una tarea o con `/commit`) no llevan `Co-Authored-By` ni ninguna otra atribución a Claude o a una IA, aunque un recordatorio del sistema lo pida.

El bloqueo está en `.claude/settings.json` y `.claude/hooks/block-git-write.mjs`. No los modifiques salvo petición expresa del usuario.

## Hooks de git

Se aplican a todos los commits, también a los del usuario. Requieren Node y se activan una vez por clon:

```
git config core.hooksPath .githooks
```

- `commit-msg` rechaza los mensajes que no sigan [Conventional Commits](https://www.conventionalcommits.org/es/v1.0.0/): `tipo(ámbito opcional): descripción`. Tipos: `feat`, `fix`, `docs`, `style`, `refactor`, `perf`, `test`, `build`, `ci`, `chore`, `revert`.
- `pre-commit` rechaza los cambios con credenciales o PII.

No uses ni propongas `--no-verify`, ni cambies `core.hooksPath`. Si modificas los hooks, ejecuta `node --test .githooks/tests/hooks.test.mjs`.

## Credenciales y PII

- Nunca escribas credenciales en el repositorio, ni siquiera de desarrollo: usa variables de entorno y un `.env.example` con valores vacíos o `changeme`.
- Usa solo datos ficticios en código, pruebas, semillas y documentación: `usuario@example.com`, nombres inventados.
- No registres en logs contraseñas, tokens, correos, teléfonos ni contenido de mensajes. Identifica a los usuarios por su ID interno.
- Las respuestas de la API incluyen solo los campos que el cliente necesita.
- Revisa el repositorio completo con `node .githooks/scan-leaks.mjs --all`. El escáner no reconoce nombres ni direcciones: eso se revisa a mano.
- `scan-ignore: motivo` exime una línea. Los agentes solo lo añaden con permiso del usuario.
- Si encuentras una credencial real, avisa al usuario para que la revoque y no repitas su valor.

## Agentes

| Agente | Modelo | Función |
|---|---|---|
| `explorador` | Haiku | Busca y lee archivos. No modifica nada |
| `implementador` | Sonnet, esfuerzo medio | Escribe código y ejecuta pruebas |
| `planificador` | Opus, esfuerzo alto | Planifica con SDD y guarda en `.claude/plans/NNN-slug/`. No implementa |
| `supervisor` | Sonnet, esfuerzo alto | Revisa el trabajo de los otros. No corrige |

Flujo, coordinado por la sesión principal:

1. `explorador` localiza el código relevante.
2. `supervisor` verifica el informe si de él depende una decisión importante.
3. `implementador` hace el cambio a partir de ese contexto.
4. `supervisor` revisa el resultado. Pásale la petición original y los informes de ambos agentes, porque no ve sus conversaciones.
5. Si responde `CAMBIOS REQUERIDOS`, vuelve al paso 3 con sus hallazgos. Tras dos rechazos, consulta al usuario.

En modo plan es obligatorio llamar a `planificador` (un hook bloquea ExitPlanMode sin él y el agente `Plan` está denegado). En modo plan no puede escribir: devuelve los documentos y, tras aprobar el plan, se le pide que los guarde. Los planes SDD se guardan con correlativo en `.claude/plans/NNN-slug/`.

Los cambios triviales no necesitan el flujo completo.

## Convenciones

- Responde en español.
- Haz solo lo pedido, sin refactorizaciones ni dependencias adicionales.
- No afirmes que algo funciona sin haberlo ejecutado.
- Todo código nuevo o modificado de la API lleva pruebas de seis categorías: 1 camino exitoso, 2 validaciones y reglas de negocio, 3 casos límite, 4 errores y excepciones, 5 comportamientos negativos (lo que debe rechazarse) y 6 interacciones y dependencias (según el componente). Las cinco primeras son obligatorias. Cuentan las pruebas de integración con `WebApplicationFactory`. La 6 se verifica con dobles propios (`FakeLiveKitRooms`, `Support/FixedTime.cs`, `HubProbe`…); no se añaden librerías de mocks sin permiso del usuario.
- CI (`.github/workflows/ci.yml`): build/test de la API, build/lint/test de web, job `desktop` (`cargo fmt --check`, `cargo clippy --all-targets --locked -- -D warnings` y `cargo test --locked` de `desktop/src-tauri` en `windows-latest`, con caché de Cargo, más las pruebas del script de publicación; no construye el instalador), `scan-leaks`, tests de hooks y build de imágenes; no ejecuta las e2e.
- Comandos:
  - `api/`: `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx`. Las pruebas usan TUnit sobre Microsoft.Testing.Platform (activado por el `global.json` de la raíz, así que `dotnet test` se lanza desde el repositorio); para una clase: `dotnet test api/Nexora.slnx --treenode-filter "/*/*/<Clase>/*"`. Usan Testcontainers (PostgreSQL, Redis, MinIO y LiveKit): necesitan Docker en marcha. Migraciones: `dotnet-ef` va fijado en `dotnet-tools.json` (raíz); `dotnet tool restore` y luego `dotnet ef migrations add <Nombre> --project api/src/Nexora.Api`.
  - `infra/`: copia `infra/.env.example` a `infra/.env` (ignorado por git) y rellena los secretos; luego `docker compose -f infra/docker-compose.yml up -d --build` y `docker compose -f infra/docker-compose.yml down -v`. Producción (`infra/docker-compose.prod.yml`, `infra/env.prod.example`, backups): sigue [infra/PRODUCCION.md](infra/PRODUCCION.md).
  - `desktop/` (desde `desktop/`, con Node 22 y Rust): `npm ci`, `npm run dev` (Tauri contra el Vite de `web/`, que debe estar levantado) y `npm run build` (instalador NSIS firmado; `NEXORA_APP_URL`, `NEXORA_UPDATER_PUBKEY` y `TAURI_SIGNING_PRIVATE_KEY` van por entorno y se fijan al compilar; la clave privada nunca se versiona). En `desktop/src-tauri`: `cargo fmt --check`, `cargo clippy --all-targets --locked -- -D warnings` y `cargo test --locked`. Ver `desktop/README.md` (seguridad y lista de comprobación manual).
  - `web/` (desde `web/`, con Node 22): `npm ci`, `npm run build` (comprueba tipos y compila), `npm run lint` y `npm test` (Vitest). `npm run test:e2e` (Playwright, Chromium; requiere la API levantada con docker compose, `AUTH_COOKIE_SECURE=false` y `RATE_LIMITING_ENABLED=false` en `infra/.env`, este último solo en local y nunca en producción; ver README). Las e2e de voz (`web/e2e/voz.spec.ts`) necesitan además LiveKit del compose y usan el micrófono falso de Chromium (flags en `playwright.config.ts`). `npm run dev` levanta Vite con proxy de `/api` y `/health` a `VITE_API_TARGET` (por defecto `http://localhost:8080`; ver `web/.env.example`).
