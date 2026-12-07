# Nexora

Aplicación tipo Discord: chat de texto, voz y pantalla compartida.

**Estado:** Fase 1 completada en `api/` e `infra/` (auth, servidores, canales, miembros, invitaciones, compose local), Fase 2 completa (backend en `api/`: mensajes, SignalR con backplane de Redis, presencia, adjuntos en MinIO por S3 y no leídos; cliente de chat en `web/`) y Fase 3 (voz) completa: backend en `api/` e `infra/` (tokens de LiveKit, webhooks firmados, estado de voz en Redis con `VoiceStateChanged`, revocación por RoomService con outbox y reconciliación) y `web/` ya tiene el cliente de voz (`web/src/voice/`: sala de LiveKit con `livekit-client`, estado por servidor, panel de voz y dispositivos); la Fase 4 (pantalla compartida) está completa: token con `screen_share` y `screen_share_audio`, `screenSharing` en el estado de voz (webhooks de pistas y reconciliación) y en `web/src/voice/` publicación con simulcast, suscripción manual solo al mirar, vista de transmisiones y pantalla completa (la cámara no se implementa). El contrato de voz está en el README. La arquitectura y las fases están en [plan-arquitectura-y-fases.md](plan-arquitectura-y-fases.md); léelo antes de proponer diseño o dependencias.

## Arquitectura prevista

| Carpeta | Contenido |
|---|---|
| `api/` | ASP.NET Core + SignalR: auth, servidores, canales, mensajes, permisos |
| `web/` | Cliente web en TypeScript + SDK JS de LiveKit (`livekit-client`) |
| `infra/` | docker-compose: API, base de datos, Redis, MinIO, LiveKit |

- Los medios (voz, video, pantalla) pasan siempre por LiveKit; no se implementa WebRTC propio.
- El backend valida los permisos del canal y emite el token de LiveKit. El cliente nunca recibe la clave secreta.
- Orden: web primero (texto → voz → pantalla); escritorio después.

**Decidido:** PostgreSQL, React (Vite + TypeScript) y comunidad privada (grupo cerrado, roles simples).

**Sin decidir:** Tauri o Electron. No elijas por tu cuenta: pregunta.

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
| `supervisor` | Sonnet, esfuerzo alto | Revisa el trabajo de los otros dos. No corrige |

Flujo, coordinado por la sesión principal:

1. `explorador` localiza el código relevante.
2. `supervisor` verifica el informe si de él depende una decisión importante.
3. `implementador` hace el cambio a partir de ese contexto.
4. `supervisor` revisa el resultado. Pásale la petición original y los informes de ambos agentes, porque no ve sus conversaciones.
5. Si responde `CAMBIOS REQUERIDOS`, vuelve al paso 3 con sus hallazgos. Tras dos rechazos, consulta al usuario.

Los cambios triviales no necesitan el flujo completo.

## Convenciones

- Responde en español.
- Haz solo lo pedido, sin refactorizaciones ni dependencias adicionales.
- No afirmes que algo funciona sin haberlo ejecutado.
- Comandos:
  - `api/`: `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx`. Las pruebas usan Testcontainers (PostgreSQL, Redis, MinIO y LiveKit): necesitan Docker en marcha.
  - `infra/`: copia `infra/.env.example` a `infra/.env` (ignorado por git) y rellena los secretos; luego `docker compose -f infra/docker-compose.yml up -d --build` y `docker compose -f infra/docker-compose.yml down -v`.
  - `web/` (desde `web/`, con Node 22): `npm ci`, `npm run build` (comprueba tipos y compila), `npm run lint` y `npm test` (Vitest). `npm run test:e2e` (Playwright, Chromium; requiere la API levantada con docker compose, `AUTH_COOKIE_SECURE=false` y `RATE_LIMITING_ENABLED=false` en `infra/.env`, este último solo en local y nunca en producción; ver README). Las e2e de voz (`web/e2e/voz.spec.ts`) necesitan además LiveKit del compose y usan el micrófono falso de Chromium (flags en `playwright.config.ts`). `npm run dev` levanta Vite con proxy de `/api` y `/health` a `VITE_API_TARGET` (por defecto `http://localhost:8080`; ver `web/.env.example`).
