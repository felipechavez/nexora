# Perfil de usuario y cuenta: plan técnico

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [tasks.md](tasks.md)

Las rutas de la API son relativas a `api/src/Nexora.Api/` y las de la web, a `web/`, salvo que se indique otra cosa.

## Hechos del código que condicionan el diseño

- `GET /api/me` es el único endpoint de cuenta (`Auth/AuthEndpoints.cs`, `Me`). `UserResponse(Guid Id, string DisplayName, string Email)` está en la línea 16 y se construye en las líneas 156 y 171.
- La cookie `nexora_refresh` usa `Path=/api/auth` (`AuthEndpoints.CookiePath`). Por eso contraseña, cerrar todas las sesiones y borrar cuenta van bajo `/api/auth/*`. El grupo actual `/api/auth` es `AllowAnonymous` con la política `auth` (línea 32): hace falta un grupo nuevo autenticado. Perfil, correo y avatar van bajo `/api/me`.
- `BuildResponse` y `DeleteRefreshCookie` de `AuthEndpoints.cs` son `private` (líneas 168 y 189): pasan a `internal` para reutilizarlos desde `Account/`.
- `User` hereda de `IdentityUser<Guid>` (`Auth/User.cs`), así que `SecurityStamp` ya existe y `ChangePasswordAsync` lo rota. Hoy el access token no lo lleva; `TokenService` tiene `Hash` (línea 45), `IssueRefreshTokenAsync`, `RotateAsync` (línea 72) y `RevokeByTokenAsync` (línea 106).
- Hoy un JWT vive 15 min sin consultar la base de datos: `Program.cs` solo define `OnMessageReceived` en `JwtBearerEvents` (línea 178). Para invalidarlo hace falta `OnTokenValidated`.
- Las políticas de límite por usuario se registran con `AddUserPolicy` (`Program.cs:210-220`); las opciones están en `RateLimitingOptions` (`Common/Options.cs:24`).
- `RealtimeState` registra por conexión solo `LocalConnection(UserId, Aborted)` (`Realtime/RealtimeState.cs:24`), sin forma de abortarla ni el stamp. `ChatHub.OnConnectedAsync` llama a `state.RegisterAsync` (línea 28). `GroupReconciliationService` ya recorre las conexiones locales cada `Presence:ReconcileSeconds`.
- `RealtimeNotifier.PublishPresenceAsync` (`Realtime/RealtimeNotifier.cs`, líneas 155-171) es el patrón para difundir a todos los servidores de un usuario.
- `MemberEndpoints.Leave` (`Servers/MemberEndpoints.cs:106-127`) es el patrón de salida de un servidor: `Revocation`, `VoiceCleanup.RemoveUser` y `voice.TryNowAsync`, más `MemberLeftAsync`. `ObjectDeletionQueue.EnqueueAsync` (`Attachments/AttachmentCleanupService.cs:8-22`) encola borrados de S3.
- Las FK a `User` con `Restrict` (mensajes, adjuntos, invitaciones `CreatedById`, moderación) impiden borrar la fila; `Members`, `ChannelReadStates`, `VoiceMutes` y `RefreshTokens` caen en cascada, pero el borrado se hace explícito para poder emitir la limpieza de voz y los eventos.
- `ApiResults.Conflict(detail)` (`Common/ApiResults.cs:17`) no admite extensiones: el 409 con `{servers:[…]}` necesita una sobrecarga nueva.
- En la web, `api/http.ts` serializa siempre JSON (línea 20 y 30) y `ApiError` (`api/errors.ts`) no guarda extensiones. `SettingsPage.tsx` importa y pinta `DesktopSection` (líneas 10 y 372). `safeHttpUrl` está en `chat/content.ts:22` y `listReducer` en `chat/messages.ts:72`.
- Las e2e dependen del enlace «Ajustes» (`ServerView.tsx:206`, `aria-label="Ajustes"`), de `.rail-user` con el nombre y del botón «Salir» (RNF-04 de [specs.md](specs.md)).
- **`dotnet-ef` no está instalado** en el equipo (ni como herramienta local —no hay `.config/dotnet-tools.json`— ni global; `dotnet tool list` en ambos ámbitos sale vacío). La migración `UserProfile` lo necesita (ver Riesgos).

## 1. Incremento 1: API de cuenta

### Modelo y migración (T-01)

- `Auth/User.cs`: `DeletedAt?`, `AvatarId?` y `AvatarContentType?` (máx. 16 en `Data/NexoraDbContext.cs`).
- Migración `UserProfile` en `Data/Migrations/` con `dotnet ef migrations add UserProfile` (requiere `dotnet-ef`; ver Riesgos). Se revisa a mano que solo añada las tres columnas y que actualice `NexoraDbContextModelSnapshot.cs`.

### Sesión y JWT (T-02, T-03)

- `Auth/TokenService.cs`:
  - `CreateAccessToken` añade el claim `sst` = `Hash(user.SecurityStamp)`.
  - Nuevos: `FindActiveFamilyAsync(presented, userId)` (familia de la cookie presentada), `RevokeAllAsync(userId, exceptFamily)` y `DeleteAllAsync(userId)`.
  - `RotateAsync` falla si la cuenta tiene `DeletedAt`.
- `Auth/SessionValidator.cs` (nuevo): lee `SecurityStamp` y `DeletedAt` por clave primaria y compara con `sst`. Se invoca desde `OnTokenValidated` en `Program.cs`; si no coincide, `context.Fail` y 401.
- Ajustar los tokens hechos a mano en `api/tests/Nexora.Api.Tests/JwtValidationTests.cs:21-38` y `HubResilienceTests.cs:108` para que lleven `sst` (o, en las pruebas que verifican otra cosa, que el usuario exista con ese stamp).

### Límite `account` (T-04)

- `Common/Options.cs`: `AccountPermitLimit = 10` y `AccountWindowSeconds = 60`.
- `Program.cs`: `AddUserPolicy("account", …)` junto a `voice-state`.

### Tiempo real (T-05)

- `Realtime/RealtimeEvents.cs`: `ChatEvents.UserUpdated` y la carga `UserUpdatedEvent(userId, displayName, avatarId)`, documentada con los demás.
- `RealtimeNotifier`: `PublishUserUpdatedAsync(userId, serverIds?)` con el patrón de `PublishPresenceAsync`; si el usuario no está en ningún servidor, envía a sus propias conexiones. `DisconnectUserAsync(userId)` aborta las conexiones locales.
- `RealtimeState`: guarda `Abort` y el stamp por conexión; `ChatHub.OnConnectedAsync` los registra (`Context.Abort` y el `sst` del token).
- `GroupReconciliationService`: aborta las conexiones locales cuyo stamp ya no coincide con el de la base de datos.

### DTO con `avatarId` (T-06)

- `UserResponse` y `MemberResponse` añaden `AvatarId`. En `MemberResponse` se coloca antes del parámetro opcional `Online` para no romper los constructores posicionales.
- Actualizar `MemberEndpoints.cs:32`, `Invites/InviteEndpoints.cs:156` (`AnnounceJoinAsync` debe leer también `AvatarId`) y `AuthEndpoints.cs:156,171`.
- `BuildResponse` y `DeleteRefreshCookie` pasan a `internal`. `ApiResults.Conflict` gana una sobrecarga con extensiones.

### Endpoints (T-07 a T-09)

`Account/AccountEndpoints.cs` (nuevo, mapeado desde `Program.cs`):

- **Helper común de contraseña actual** (`Account/CurrentPassword.cs`, nuevo; lo usan correo, contraseña y borrado): `IsLockedOutAsync` primero (bloqueado → el mismo 400 que una contraseña errónea, sin comprobarla), `CheckPasswordAsync` explícito, `AccessFailedAsync` solo si la actual es errónea y `ResetAccessFailedCountAsync` si acierta. Una validación de otro campo (correo inválido, nueva contraseña fuera de política, `ELIMINAR` mal escrito) no cuenta como fallo. Motivo: `ChangePasswordAsync` no llama a `AccessFailedAsync`, así que sin el helper el endpoint de contraseña permitiría fuerza bruta de la actual sin bloqueo.
- `PATCH /api/me` `{displayName}` → 200 `UserResponse` · 400. Reutiliza `ValidationErrors.Name(…, 32)`. Emite `UserUpdated`.
- `PUT /api/me/email` `{email, currentPassword}` → 200 · 400 · 409 genérico. Verifica con el helper común, asigna `Email = UserName` y guarda con `users.UpdateAsync`. No registra el correo.
- `POST /api/auth/password` `{currentPassword, newPassword}` → 200 `AuthResponse` · 400. Verifica con el helper común y **solo después** llama a `ChangePasswordAsync`; familia actual por `FindActiveFamilyAsync`; `RevokeAllAsync(userId, exceptFamily)`; si no hay cookie o familia, `RevokeAllAsync` sin excepción y `IssueRefreshTokenAsync` con cookie nueva; `DisconnectUserAsync` y un access token nuevo con `BuildResponse`.
- `POST /api/auth/logout-all` → 204. Rota el stamp (`UpdateSecurityStampAsync`), `RevokeAllAsync` sin excepción, `DeleteRefreshCookie` y `DisconnectUserAsync`.
- `POST /api/auth/delete-account` `{password, confirmation}` → 204 · 400 · 409 `{servers:[{id,name}]}`. Verifica la contraseña con el helper común y después abre la transacción con `SELECT … FOR UPDATE` sobre el usuario:
  1. Si es Owner, 409.
  2. Captura `serverIds` (membresías) **antes** de borrarlas.
  3. Por servidor, `MemberEndpoints.Revocation` y `VoiceCleanup.RemoveUser`.
  4. `ExecuteDelete` de `Members`, `ChannelReadStates`, `VoiceMutes` (UserId), `Invites` (CreatedById) y `RefreshTokens`.
  5. Punto de extensión del avatar: se deja un hueco comentado; en T-14/T-15 se encola la clave con la sobrecarga nueva `ObjectDeletionQueue.EnqueueAsync(db, IEnumerable<string> keys, now, ct)` (la actual solo admite `IQueryable<string>`, `AttachmentCleanupService.cs:11`) o con un `Select` sobre `Users` antes de anonimizar; la clave se lee antes de poner `AvatarId` a null.
  6. Anonimiza la fila con EF directo: `Email`, `NormalizedEmail`, `UserName`, `NormalizedUserName`, `PasswordHash` y `PhoneNumber` a null; nombre «Usuario eliminado»; stamps nuevos; `LockoutEnd = DateTimeOffset.MaxValue`; `DeletedAt`. Al ser nulos los campos únicos, el correo puede registrarse de nuevo.
  Después del commit: `UserUpdated` con `PublishUserUpdatedAsync(userId, serverIds)` (con los `serverIds` capturados; ya no se pueden consultar), `MemberLeftAsync` por servidor, `voice.TryNowAsync`, `DisconnectUserAsync` y log solo con el ID.
- Los endpoints de `/api/auth/*` van en un grupo nuevo `RequireAuthorization()` y `RequireRateLimiting("account")`. Los de `/api/me*` usan también `account` salvo `GET /api/me`.

### Pruebas (T-10)

`api/tests/Nexora.Api.Tests/AccountTests.cs`, con el patrón de `AuthTests.cs:128-137` y `ApiFactory.CreateUserAsync` (`Support/ApiFactory.cs:110`). Cubren:

- renombrar y su evento (llega a compañeros, no a extraños; un usuario sin servidores lo recibe en sus propias conexiones);
- el correo; la contraseña (incluido el caso sin cookie) y las sesiones;
- el bloqueo: 5 contraseñas actuales erróneas bloquean la cuenta en correo, contraseña y borrado, y una nueva fuera de política no suma fallos;
- cerrar todas las sesiones con el hub cerrado;
- el borrado: Owner→409; después login, refresh y `/me` fallan, la fila queda anonimizada (los seis campos a null), los mensajes conservan el autor «Usuario eliminado», el otro miembro recibe `UserUpdated` y `MemberLeft`, y el correo se puede volver a registrar **con una invitación** (`Register` la exige salvo al primer usuario);
- un token sin `sst`→401;
- logs sin correo ni contraseñas, con `CaptureLoggerProvider` (`Support/ApiFactory.cs:198-213`);
- el límite `account`: 11 peticiones → 429, con una `ApiFactory` propia con `RateLimiting:Enabled=true` (patrón de `AuthTests.cs:260-279`).

Las pruebas de RF-01 (`avatarId` en `me`, `members` y `MemberJoined`; ausencia de `avatarContentType`, `deletedAt` y `securityStamp`) van junto a T-06 (`AuthTests`/pruebas de miembros e invitaciones).

## 2. Incremento 2: API del avatar

- `Attachments/ObjectStorage.cs`: `AvatarOptions` (`MaxSizeBytes = 512 * 1024`, `DownloadUrlMinutes = 60`, sección de configuración propia) y `IObjectStorage.PutAsync` (hoy solo hay subida prefirmada, no escritura desde la API).
- `Account/AvatarImages.cs`: `Detect(ReadOnlySpan<byte>)` devuelve el tipo (`image/png`, `image/jpeg`, `image/webp`) o null. PNG por la firma de 8 bytes, JPEG por `FF D8 FF` y WebP por `RIFF….WEBP`. GIF y SVG → null.
- `Account/AvatarEndpoints.cs`:
  - `PUT /api/me/avatar`: lee el cuerpo con límite (`MaxSizeBytes`+1; 413 si lo supera, también por `Content-Length`), `Detect`, `avatarId` nuevo, `PutAsync` en `avatars/{userId:N}/{avatarId:N}`, encola la clave anterior y emite `UserUpdated`. 200 · 400 · 413.
  - `DELETE /api/me/avatar` → 200 `UserResponse` (igual que `PUT`: el cliente actualiza con la respuesta).
  - Borrado de cuenta: `ObjectDeletionQueue.EnqueueAsync` gana una sobrecarga para claves sueltas (`IEnumerable<string>`) y el punto de extensión de T-09 encola el avatar vigente.
  - `GET /api/users/{id}/avatar` → `{url, expiresAt}` o 404. Patrón de `AttachmentEndpoints.Download` / `CreateDownloadUrl`; permiso: uno mismo o compañero de servidor (consulta sobre `Members`).
- Pruebas `AvatarTests.cs`: tipos válidos; bytes falsos, GIF y SVG → 400; cuerpo grande → 413; dueño y compañeros obtienen la URL y un extraño, 404; al sustituir o borrar, la clave anterior se elimina mediante la cola; se difunde `UserUpdated`; y, al borrar la cuenta de un usuario con avatar, su clave queda en `ObjectDeletions` (este caso vive aquí porque en el incremento 1 aún no existe el avatar).

## 3. Incremento 3: configuración de usuario en la web

- **Capa de API:**
  - `api/http.ts`: acepta un `Blob` como cuerpo y lo envía con su `Content-Type`, sin `JSON.stringify`.
  - `api/errors.ts`: `ApiError.extensions` (resto del ProblemDetails, para `servers` del 409).
  - `api/types.ts`: `avatarId` en `User` y `Member`.
  - `api/client.ts`: `accountApi` (perfil, correo, contraseña, avatar, cerrar todas las sesiones y borrar). `changePassword` hace `setAccessToken` con el token nuevo, como `startSession` (`client.ts:8-11`).
- **Estado:**
  - `auth/AuthContext.tsx`: `updateUser` (fusión parcial de `displayName` y `avatarId`; conserva el correo), `logoutAll` y `deleteAccount`.
  - `realtime/events.ts`: `UserUpdated`.
  - `realtime/client.ts`: un 401 al conectar fuerza `refreshSession()`.
- **Rutas** (`App.tsx`): `/settings` con las subrutas `account` (índice), `voice`, `desktop`, `notifications`, `sessions` y `danger`.
- **`pages/AppLayout.tsx`:**
  - El avatar del rail pasa a ser un `NavLink to="/settings"` con `aria-label="Configuración de usuario"`.
  - Se mantienen el texto oculto «Sesión de …» y el botón «Salir».
  - Escucha `UserUpdated` del propio usuario y llama a `updateUser`.
- **`pages/UserSettingsPage.tsx`:** `<nav aria-label="Secciones de configuración">` y `<Outlet/>`. Escritorio solo con `isDesktop()`.
- **Secciones en `src/account/`:**
  - `AccountSection.tsx`: avatar con vista previa en canvas, nombre, correo y contraseña.
  - `avatarImage.ts`: recorte cuadrado de 256 px a WebP o PNG; rechaza archivos de más de 10 MB antes de decodificar. Decodifica con `createImageBitmap(file)` y `canvas`, nunca con `<img src=blob:>` ni `data:` (la CSP, `infra/Caddyfile:70,75`, no admite `blob:` ni `data:` en `img-src`); la vista previa se pinta en el `canvas`. Las funciones puras (tamaño de recorte, elección de formato) se separan para probarlas.
  - `VoiceSection.tsx`: `Room.getLocalDevices`, `loadDevice` y `saveDevice` de `voice/devices.ts`, `supportsOutputSelection` y `useVoice().setDevice` si hay llamada.
  - `NotificationsSection.tsx`: `useUnread().notificationPermission` y `requestNotifications`.
  - `SessionsSection.tsx`: `ConfirmDialog` y `logoutAll`.
  - `DangerZoneSection.tsx`: servidores propios de `useServers()` con `role === "Owner"`; si hay alguno, enlaces y botón desactivado; si no, contraseña y `ELIMINAR`. Ante un 409 recarga los servidores y muestra la lista.
- **`pages/SettingsPage.tsx`:** se quita `DesktopSection` (import de la línea 10 y uso de la 372). Pasa intacta a la subruta `desktop`.
- **Reutilizar:** `components/Field.tsx`, `Alert.tsx`, `Dialogs.tsx` (`ConfirmDialog`), `hooks.ts` (`errorText`, línea 56) y las clases `.settings`, `.danger-zone` y `button.danger` de `styles.css`.
- **Vitest:** `UserSettingsPage.test.tsx` (menú, Mi cuenta, Voz y audio, Notificaciones, Sesiones y Zona de peligro), `avatarImage.test.ts`, `api/http.test.ts` (Blob), 401 al conectar en `realtime/client.test.ts`, `auth/AuthContext.test.tsx` (`updateUser` parcial) y `pages/AppLayout.test.tsx` (enlace del rail y `UserUpdated` propio).

## 4. Incremento 4: avatar en todos los sitios

- **`components/Avatar.tsx`:** imagen o inicial; acepta `children` (punto de presencia); vuelve a la inicial si la imagen falla.
- **`profile/avatarCache.ts`:** caché por `userId:avatarId` que no repite peticiones simultáneas; vuelve a pedir la URL con menos de 60 s de vida; valida con `safeHttpUrl`.
- **CSS:** `.avatar-img` en `styles.css`.
- **Sitios a sustituir:** `AppLayout.tsx:116`, `ServerView.tsx:98-112` y `:284`, `MembersDrawer.tsx:18`, `MessageItem.tsx:90` (avatar desde los miembros; ex-miembros con la inicial) y `VoiceParticipants.tsx:85` (prop `profileOf(userId)` construida desde los miembros, que devuelve `{displayName, avatarId}` y se usa también en el texto y los `aria-label` de la fila: el `displayName` del estado de voz en Redis queda desfasado tras un renombrado).
- **`UserUpdated`:** `ServerView` actualiza los miembros con `members.setData`; `ChatChannel` aplica `renameAuthor` (acción nueva de `listReducer`, `chat/messages.ts:72`).
- **Pruebas:** `Avatar.test.tsx`, `avatarCache.test.ts`, `messages.test.ts` (`renameAuthor`), `MembersDrawer.test.tsx` (ya existe; se amplía), `VoiceParticipants` (nombre y `aria-label` desde los miembros) y una prueba de `ServerView`/miembros para `UserUpdated` (`members.setData`).

## 5. Incremento 5: e2e y documentación

- `web/e2e/perfil.spec.ts`: renombrar (el otro cliente lo ve sin recargar); subir un avatar (rail y otro cliente); cambiar la contraseña y volver a entrar con la nueva; cerrar todas las sesiones (la segunda página acaba en `/login`); borrado (siendo Owner se bloquea; tras borrar el servidor, se borra la cuenta, el login falla y el otro usuario ve «Usuario eliminado»).
- `README.md`: endpoints, evento, límites del avatar, política `account` y claim `sst`.
- `AGENTS.md`: línea de estado.
- `desktop/README.md`: los ajustes de escritorio pasan a Configuración de usuario → Escritorio.

## Archivos afectados

- `api/`: `Auth/User.cs`, `Auth/TokenService.cs`, `Auth/SessionValidator.cs` (nuevo), `Auth/AuthEndpoints.cs`, `Account/AccountEndpoints.cs`, `Account/AvatarEndpoints.cs`, `Account/AvatarImages.cs`, `Account/CurrentPassword.cs` (nuevos), `Attachments/ObjectStorage.cs`, `Attachments/AttachmentCleanupService.cs` (sobrecarga de `EnqueueAsync`), `Common/Options.cs`, `Common/ApiResults.cs`, `Data/NexoraDbContext.cs`, `Data/Migrations/*UserProfile*`, `Program.cs`, `Realtime/{RealtimeEvents,RealtimeNotifier,RealtimeState,ChatHub,GroupReconciliationService}.cs`, `Servers/MemberEndpoints.cs`, `Invites/InviteEndpoints.cs`; pruebas `AccountTests.cs`, `AvatarTests.cs` (nuevos), `JwtValidationTests.cs`, `HubResilienceTests.cs`.
- `web/src/`: `api/{http,errors,types,client}.ts`, `auth/AuthContext.tsx`, `realtime/{events,client}.ts`, `App.tsx`, `pages/{AppLayout,SettingsPage,ServerView,MembersDrawer,UserSettingsPage}.tsx`, `account/*` (nuevo), `components/Avatar.tsx` (nuevo), `profile/avatarCache.ts` (nuevo), `chat/{MessageItem,ChatChannel,messages}.ts(x)`, `voice/VoiceParticipants.tsx`, `styles.css`, y las pruebas Vitest indicadas.
- `web/e2e/perfil.spec.ts` (nuevo). Documentación: `README.md`, `AGENTS.md`, `desktop/README.md`.

## Riesgos y mitigación

- **`dotnet-ef` no está instalado** (ni local ni global). La migración `UserProfile` no se puede generar sin él. Mitigación: antes de T-01, instalarlo como herramienta global (`dotnet tool install --global dotnet-ef`, con versión alineada con la de EF Core del proyecto) o local (manifiesto `.config/dotnet-tools.json`, que añadiría un archivo al repositorio y exige permiso del usuario). Instalar herramientas es una acción del usuario o requiere su aprobación. Alternativa si no se instala: escribir a mano la migración y su `Designer`, y actualizar el snapshot, con una prueba que compare el modelo con el snapshot; es más frágil.
- **Petición en curso durante el borrado.** El `FOR UPDATE` serializa los INSERT con FK al usuario. Tras el commit se repite el borrado de membresías y se registra un warning (solo IDs) si aparece un Owner.
- **Coste del stamp.** Una consulta por clave primaria en cada petición autenticada. Se podría cachear unos segundos si llegara a pesar.
- **Fuerza bruta de la contraseña actual con un JWT robado.** La limitan la política `account` y el bloqueo de Identity, **siempre que** todos los endpoints pasen por el helper común (`ChangePasswordAsync` por sí solo no cuenta fallos; hay una prueba de que 5 fallos bloquean en los tres endpoints).
- **El 409 por correo duplicado revela que existe.** Lo limitan la contraseña obligatoria y el rate limit.
- **Tokens generados a mano en pruebas existentes.** Sin `sst` darían 401; se ajustan en T-03 antes de lanzar la suite.
- **Un 401 al negociar SignalR** se confunde con sesión caducada: el cliente refresca la sesión una vez y, si falla, va a `/login` (sin bucle).
- **Romper selectores de las e2e.** El enlace nuevo no contiene «Ajustes»; la lista de RNF-04 es la comprobación del supervisor.
- **Formato WebP en el navegador.** Si `canvas.toBlob("image/webp")` devuelve PNG, se usa PNG; ambos están admitidos.
- **Avatar ajeno con URL prefirmada de 60 min.** Un usuario expulsado de todos los servidores en común conserva una URL ya emitida hasta que caduca; es el mismo riesgo que los adjuntos y se acepta.

## Verificación

- `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx` (con Docker en marcha).
- En `web/`: `npm run build`, `npm run lint` y `npm test`.
- `npm run test:e2e`, con la API levantada con docker compose, `AUTH_COOKIE_SECURE=false` y `RATE_LIMITING_ENABLED=false` en local (solo local, nunca en producción). Incluye `perfil.spec.ts`, `sesion.spec.ts`, `flujos.spec.ts` y `capturas.spec.ts`.
- `node .githooks/scan-leaks.mjs --all`.
- Prueba manual con dos navegadores: renombrar y subir un avatar se ve en el otro; cerrar todas las sesiones expulsa al otro; borrar la cuenta. En la app de escritorio, comprobar que Escritorio aparece en la configuración de usuario y ya no en los ajustes de servidor (sin inyectar teclas ni abrir el navegador del usuario).

## Orden de entrega

Cinco incrementos revisables, cada uno con build, pruebas y revisión del supervisor (como mucho dos vueltas de cambios antes de consultar al usuario):

- (1) API de cuenta.
- (2) API del avatar.
- (3) Configuración de usuario en la web.
- (4) Avatar en todos los sitios.
- (5) e2e y documentación.

Los comandos de commit se entregan al final (Conventional Commits, sin atribución a IA); commit y push los hace el usuario.
