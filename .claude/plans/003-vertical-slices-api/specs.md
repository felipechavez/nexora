# Vertical slices en la API: especificaciones

Documentos relacionados: [intent.md](intent.md) · [plan.md](plan.md) · [tasks.md](tasks.md)

Cada requisito tiene un identificador, una descripción y criterios de aceptación (CA) comprobables, en forma Dado/Cuando/Entonces donde aplica. Las rutas son relativas a `api/src/Nexora.Api/`, y las de pruebas, a `api/tests/Nexora.Api.Tests/`, salvo que se indique otra cosa. «Igual que hoy» significa igual que el código en el commit `9d5cc03`, del que parte este plan.

## Requisitos funcionales

### RF-01 Estructura de slices

- Cada uno de los 49 endpoints HTTP (lista en RF-05) vive en su propio archivo `<Área>/<CasoDeUso>.cs`, dentro de la carpeta del área existente.
- Cada archivo declara una clase estática pública con el nombre del caso de uso y estos tipos anidados públicos:
  - `Command` o `Query`: un `sealed record` que implementa `IRequest<IResult>`.
  - `Validator`: hereda de `NexoraValidator<Command>`. Solo existe si el caso de uso valida la forma.
  - `Handler`: implementa `IRequestHandler<Command, IResult>`.
  - `Map(...)`: registra la ruta sobre el grupo o la aplicación que recibe y devuelve el `RouteHandlerBuilder`. Su delegado solo construye el comando y devuelve `sender.Send(command, ct)`.
- `XxxEndpoints.Map(IEndpointRouteBuilder app)` se conserva en cada área como compositor: crea los grupos con la misma ruta base, `RequireAuthorization`, `AllowAnonymous` y `RequireRateLimiting` que hoy, y llama al `Map` de cada slice. Las líneas `Program.cs:291-303` no cambian.
- Los DTO de respuesta y los records de petición públicos (`ChannelResponse`, `MessageDto`, `MessagePage`, `MemberResponse`, `ServerResponse`, `UploadResponse`, `DownloadResponse`, `BanResponse`, `InviteResponse`, `UnreadResponse`, `ModerationLogPage`, `UserResponse`, `AuthResponse`, `OwnedServer`, `VoiceTokenResponse`, `VoiceChannelState`, `CreateChannelRequest`, etc.) siguen siendo tipos de primer nivel, con el mismo nombre, el mismo espacio de nombres y las mismas propiedades. Las pruebas usan varios de ellos.

**Criterios de aceptación**

- Dado el árbol final, cuando se cuentan los archivos de slice, entonces hay uno por endpoint (49) y ningún `XxxEndpoints.cs` contiene lógica de negocio: solo grupos y llamadas a `Map`.
- `Program.cs:291-304` es idéntico al de hoy.
- Las pruebas existentes compilan sin cambios (no se renombra ni se mueve de espacio de nombres ningún tipo que usen).

### RF-02 Registro de MediatR, FluentValidation y el behavior

- `Nexora.Api.csproj` añade exactamente `MediatR` 12.5.x, `FluentValidation` 12.x y `FluentValidation.DependencyInjectionExtensions` 12.x (versiones fijas, sin rangos).
- `Program.cs` registra:
  - `AddMediatR` con el ensamblado de la API y el `ValidationBehavior<,>` como behavior abierto.
  - `AddValidatorsFromAssemblyContaining<Program>(includeInternalTypes: true)`.
  - `RequestValidation` como scoped.
  - `AddHttpContextAccessor()`, a partir del incremento de Auth.

**Criterios de aceptación**

- `dotnet build api/Nexora.slnx` sin advertencias (`TreatWarningsAsErrors`), incluidas las de auditoría de NuGet.
- Una prueba de arquitectura resuelve `IValidator<T>` desde el contenedor para cada `AbstractValidator<T>` del ensamblado y comprueba que ninguno quedó sin registrar.
- Una prueba de arquitectura comprueba que cada tipo del ensamblado que implementa `MediatR.IBaseRequest` implementa `IRequest<IResult>` y tiene exactamente un handler registrado.
- Una prueba de arquitectura comprueba que todo comando que implementa `IValidateAfterAccess` tiene al menos un `IValidator<T>` registrado.

### RF-03 `ValidationBehavior` y formato de errores

- Para un comando **sin** `IValidateAfterAccess`, el behavior ejecuta todos los `IValidator<TRequest>` registrados antes del handler. Si hay fallos, devuelve `Results.ValidationProblem(errors)` sin llamar al handler.
- `errors` es un `Dictionary<string, string[]>`:
  - Clave: el `PropertyName` del fallo, fijado con `OverridePropertyName`.
  - Valor: un array con **un solo mensaje**, el primer fallo de esa clave.
  - Las claves van en el orden de la primera aparición, que coincide con el orden en que se definen las reglas.
- La llamada es exactamente `Results.ValidationProblem(errors)`, sin título, tipo ni detalle personalizados. Es la misma que hacía `ValidationErrors.ToResult()` (`Common/ApiResults.cs:54`).
- Si no hay validadores registrados, o no hay fallos, se llama al handler.
- La lógica de validar y dar formato vive solo en `RequestValidation.ValidateAsync<T>(T request, CancellationToken ct)`, que devuelve `IResult?`. El behavior y los handlers del RF-04 la usan.

**Criterios de aceptación**

- Dado `POST /api/servers` con `{"name":"   "}`, entonces 400 con `title` «One or more validation errors occurred.», `status` 400, `type` igual que hoy y `errors` = `{"name":["Debe tener entre 1 y 100 caracteres."]}`.
- Dado `POST /api/auth/register` con todos los campos inválidos, entonces `errors` tiene exactamente las claves `email`, `displayName`, `password` e `inviteCode`, en ese orden, cada una con un mensaje (RF-06).
- Dado un comando con un validador que produce dos fallos en la misma clave, entonces la respuesta solo incluye el primero (prueba unitaria `ValidationBehaviorTests`).
- Dado un comando que implementa `IValidateAfterAccess`, entonces el behavior no lo valida (prueba unitaria).
- Ninguna respuesta incluye `AttemptedValue`, `ErrorCode` ni otros campos de FluentValidation.

### RF-04 Validación después del acceso

- Los comandos de los endpoints marcados como «H» en RF-05 implementan `IValidateAfterAccess`.
- Su handler, justo después de las comprobaciones de acceso que hoy preceden a la validación, llama a `RequestValidation.ValidateAsync(command, ct)` y, si devuelve un resultado, lo retorna sin hacer nada más.
- Las comprobaciones de acceso que hoy van antes de la validación son `ServerAccess.RequireAsync` y, en Mensajes, Lectura y Adjuntos, `MessageSupport.RequireTextChannelAsync`.

**Criterios de aceptación**

- Dado un usuario que no es miembro del servidor, cuando envía un cuerpo inválido a cualquier endpoint «H», entonces recibe 404 «El servidor no existe.» y no 400.
- Dado un Member, cuando envía un cuerpo inválido a un endpoint «H» que exige Admin u Owner, entonces recibe 403 y no 400.
- Dado `POST …/messages` sobre un canal de voz con el contenido vacío, entonces 400 «Este canal no admite mensajes: no es de texto.» (`ApiResults.BadRequest`) y no el `ValidationProblem` del contenido.

### RF-05 Orden de comprobaciones por endpoint

El orden de cada fila es contractual. En la columna «Val.»:

- **P**: el `ValidationBehavior` valida antes del handler.
- **H**: el handler valida tras el acceso (RF-04).
- **E**: validación dependiente del estado en el handler (RF-07).
- **—**: sin `ValidationProblem`.

Acceso: «404/403 (Rol)» es `ServerAccess.RequireAsync` con ese rol mínimo; «canal texto» es `RequireTextChannelAsync` (404 servidor → 404 canal → 400 no es de texto).

| # | Endpoint | Grupo y límite | Val. | Orden actual (verificado) |
|---|---|---|---|---|
| 1 | `POST /api/auth/register` | `/api/auth` `AllowAnonymous`, `auth` | P, E | forma → 403 registro cerrado → 409 duplicado → 400 `password` (política) → 201 (`Auth/AuthEndpoints.cs:48-94`) |
| 2 | `POST /api/auth/login` | ídem | P | forma → 401 credenciales (inexistente, bloqueado o errónea) → 200 (`:101-125`) |
| 3 | `POST /api/auth/refresh` | ídem | — | 401 y borra la cookie, o 200 y rota la cookie (`:128-141`) |
| 4 | `POST /api/auth/logout` | ídem | — | 204 y borra la cookie (`:143-150`) |
| 5 | `GET /api/me` | app, `RequireAuthorization`, **sin** límite | — | 401 si el usuario no existe → 200 (`:152-158`) |
| 6 | `PATCH /api/me` | `/api/me` auth, `account` | P | forma → 401 → 400 «No se pudo guardar el perfil.» → 200 (`Account/AccountEndpoints.cs:51-67`) |
| 7 | `PUT /api/me/email` | ídem | P, E | forma → 401 → 400 `currentPassword` (bloqueo o error) → 409 → 400/409 de `UpdateAsync` → 200 (`:69-98`) |
| 8 | `POST /api/auth/password` | `/api/auth` auth, `account` | P, E | forma → 401 → 400 `currentPassword` → 400 `newPassword` (política) → 200 (`:100-134`) |
| 9 | `POST /api/auth/logout-all` | ídem | — | 401 → 204 (`:136-149`) |
| 10 | `POST /api/auth/delete-account` | ídem | P, E | forma → 401 → 400 `password` → [tx] 401 si ya está borrada → 409 propietario con `servers` → 204 (`:151-235`) |
| 11 | `PUT /api/me/avatar` | `/api/me/avatar` auth, `account` | — | 413 → 400 vacío → 400 tipo no admitido → 400 tipo no coincide → 401 → 200 (`Account/AvatarEndpoints.cs:54-103`) |
| 12 | `DELETE /api/me/avatar` | ídem | — | 401 → 200 (`:105-131`) |
| 13 | `GET /api/users/{id}/avatar` | app, `RequireAuthorization`, sin límite | — | 404 → 200 (`:137-158`) |
| 14 | `POST /api/servers` | `/api/servers` auth | P | forma → 201 (`Servers/ServerEndpoints.cs:28-47`) |
| 15 | `GET /api/servers` | ídem | — | 200 (`:49-59`) |
| 16 | `GET /api/servers/{serverId}` | ídem | — | 404 (Member) → 200 (`:61-68`) |
| 17 | `PATCH /api/servers/{serverId}` | ídem | H | 404/403 (Admin) → forma → 200 (`:70-84`) |
| 18 | `DELETE /api/servers/{serverId}` | ídem | — | 404/403 (Owner) → 204 (`:86-112`) |
| 19 | `GET …/members` | `/api/servers/{serverId}/members` auth | — | 404 (Member) → 200 (`Servers/MemberEndpoints.cs:24-39`) |
| 20 | `DELETE …/members/me` | ídem | — | 404 (Member) → 403 propietario → 204 (`:106-127`) |
| 21 | `PATCH …/members/{userId}` | ídem | H | 404/403 (Owner) → forma `role` → 404 miembro → 400 propietario → 204 (`:41-63`) |
| 22 | `DELETE …/members/{userId}` | ídem | — | 404/403 (Admin) → 400 a sí mismo → 404 miembro → 403 jerarquía → 204 (`:81-104`) |
| 23 | `GET …/channels` | `/api/servers/{serverId}/channels` auth | — | 404 (Member) → 200 (`Channels/ChannelEndpoints.cs:30-39`) |
| 24 | `POST …/channels` | ídem | H | 404/403 (Admin) → forma → 201 (`:41-69`) |
| 25 | `PATCH …/channels/{channelId}` | ídem | H, E | 404/403 (Admin) → forma (`name` si viene, `position`) → 404 canal → 400 `e2ee` en canal de texto → 200 (`:71-109`) |
| 26 | `DELETE …/channels/{channelId}` | ídem | — | 404/403 (Admin) → 404 canal → 204 (`:111-141`) |
| 27 | `POST …/invites` | `/api/servers/{serverId}/invites` auth | H | 404/403 (Admin) → forma → 201 (`Invites/InviteEndpoints.cs:49-77`) |
| 28 | `GET …/invites` | ídem | — | 404/403 (Admin) → 200 (`:79-88`) |
| 29 | `DELETE …/invites/{inviteId}` | ídem | — | 404/403 (Admin) → 404 invitación → 204 (`:90-98`) |
| 30 | `POST /api/invites/{code}/accept` | app, `RequireAuthorization` | — | 404 si el código pasa de 64 → 404 código → 200 si ya es miembro → 403 veto → 404 o 200 si es concurrente → 200 (`:100-147`) |
| 31 | `GET …/messages` | `…/channels/{channelId}/messages` auth | H | canal texto → `limit` → 200 (`Messages/MessageEndpoints.cs:31-65`) |
| 32 | `POST …/messages` | ídem, `messages` | H, E | canal texto → forma (`attachmentIds`, `content`) → 400 `attachmentIds` (estado) → 409 → 201 (`:67-134`) |
| 33 | `PATCH …/messages/{messageId}` | ídem, `message-edits` | E | canal texto → 404 → 403 autor → 400 `content` → 404 por carrera → 200 (`:136-183`) |
| 34 | `DELETE …/messages/{messageId}` | ídem, `message-edits` | — | canal texto → 404 → 403 → 204 (`:185-229`) |
| 35 | `PUT …/channels/{channelId}/read` | app, `RequireAuthorization` | H | canal texto → `messageId` → 404 mensaje → 204 (`Messages/ReadStateEndpoints.cs:30-55`) |
| 36 | `GET /api/servers/{serverId}/unread` | ídem | — | 404 (Member) → 200 (`:57-92`) |
| 37 | `POST …/attachments` | `…/channels/{channelId}/attachments` auth, `uploads` | H | canal texto → forma → 201 (`Attachments/AttachmentEndpoints.cs:23-63`) |
| 38 | `GET …/attachments/{attachmentId}` | ídem | — | canal texto → 404 → 200 (`:70-85`) |
| 39 | `POST …/channels/{channelId}/voice/token` | `/api/servers/{serverId}` auth, `voice` | — | 404 (Member) → 404 canal → 400 no es de voz → 409 sala llena → 200 (`Voice/VoiceEndpoints.cs:27-97`) |
| 40 | `GET …/voice` | ídem | — | 404 (Member) → 200 (`:99-109`) |
| 41 | `PUT …/voice/me` | ídem, `voice-state` | H | 404 (Member) → forma → 409 si no está en voz → 204 (`:111-134`) |
| 42 | `GET …/bans` | `/api/servers/{serverId}` auth | — | 404/403 (Admin) → 200 (`Moderation/ModerationEndpoints.cs:56-67`) |
| 43 | `PUT …/bans/{userId}` | ídem, `message-edits` | — | 404/403 (Admin) → 400 a sí mismo → 404 usuario → 403 jerarquía → 204 / 409 (`:69-109`) |
| 44 | `DELETE …/bans/{userId}` | ídem, `message-edits` | — | 404/403 (Admin) → 400 a sí mismo → 204 (`:111-128`) |
| 45 | `PUT …/voice/mutes/{userId}` | ídem, `voice-state` | — | `RequireVoiceTargetAsync` (miembro obligatorio) → 204 (`:146-170`) |
| 46 | `DELETE …/voice/mutes/{userId}` | ídem, `voice-state` | — | `RequireVoiceTargetAsync` (miembro opcional) → 204 (`:172-192`) |
| 47 | `POST …/voice/{userId}/disconnect` | ídem, `voice-state` | — | `RequireVoiceTargetAsync` → 409 si no está en voz → 204 (`:194-217`) |
| 48 | `POST …/voice/{userId}/stop-screen` | ídem, `voice-state` | — | `RequireVoiceTargetAsync` → 409 / 502 → 204 (`:219-238`) |
| 49 | `GET …/moderation-log` | ídem | H | 404/403 (Admin) → `limit` → 200 (`:240-268`) |

`RequireVoiceTargetAsync` (`Moderation/ModerationEndpoints.cs:131-144`): 404/403 (Admin) → 400 a sí mismo → 404 miembro (si es obligatorio) → 403 jerarquía.

**Criterios de aceptación**

- Las pruebas de contrato (RF-11) cubren, en cada endpoint P, H o E, al menos un cuerpo inválido. En cada endpoint H cubren además «no miembro y cuerpo inválido → 404» y, si exige Admin u Owner, «Member y cuerpo inválido → 403».
- Las pruebas pasan con el código de hoy y con el migrado.

### RF-06 Reglas de forma equivalentes

Cada validador reproduce literalmente la condición, la clave y el mensaje de hoy. Las reglas de un mismo validador se definen en el orden de la tabla.

| Slice | Clave → condición de error → mensaje |
|---|---|
| `Register` | `email` → recortado: vacío, más de 256 o `MailAddress.TryCreate` falla o `Address` ≠ texto → «El correo no es válido.»; `displayName` → `ValidName(32)`; `password` → `IsNullOrEmpty` o más de 128 → «La contraseña es obligatoria y debe tener como máximo 128 caracteres.»; `inviteCode` → no nulo y más de 64 → «El código de invitación no es válido.» |
| `Login` | `email` → `IsNullOrWhiteSpace` o más de 256 (sin recortar) → «El correo es obligatorio.»; `password` → `IsNullOrEmpty` o más de 128 → «La contraseña es obligatoria.» |
| `UpdateProfile` | `displayName` → `ValidName(32)` |
| `ChangeEmail` | `email` → como en `Register`; `currentPassword` → `IsNullOrEmpty` o más de 128 → «La contraseña actual es obligatoria.» |
| `ChangePassword` | `currentPassword` → ídem; `newPassword` → `IsNullOrEmpty` o más de 128 → «La contraseña nueva es obligatoria y debe tener como máximo 128 caracteres.» |
| `DeleteAccount` | `password` → `IsNullOrEmpty` o más de 128 → «La contraseña es obligatoria.»; `confirmation` → distinto de `ELIMINAR` (ordinal) → «Escribe ELIMINAR para confirmar.» |
| `CreateServer`, `RenameServer` | `name` → `ValidName(100)` |
| `CreateChannel` | `name` → `ValidName(100)`; `type` → nulo o no definido → «El tipo debe ser Text o Voice.»; `position` → no nulo y fuera de 0-10000 → «La posición debe estar entre 0 y 10000.»; `e2ee` → `true` y `type` ≠ `Voice` → «El cifrado de extremo a extremo solo se aplica a canales de voz.» |
| `UpdateChannel` | `name` → solo si no es nulo, `ValidName(100)`; `position` → como en `CreateChannel` |
| `ChangeMemberRole` | `role` → distinto de `Admin` y de `Member` (incluidos nulo y `Owner`) → «El rol debe ser Admin o Member.» |
| `CreateInvite` | `expiresAt` → no nulo y (≤ ahora o > ahora + 365 días) → «La caducidad debe ser futura y de como máximo 365 días.»; `maxUses` → no nulo y fuera de 1-1000 → «El máximo de usos debe estar entre 1 y 1000.» |
| `ListMessages`, `GetModerationLog` | `limit` → `limit ?? 50` fuera de 1-100 → «El límite debe estar entre 1 y 100.» |
| `CreateMessage` | `attachmentIds` → más de 10 distintos o con repetidos → «Máximo 10 adjuntos distintos por mensaje.»; `content` → `MessageSupport.ContentError(raw, hasAttachments: distintos > 0)`, con los tres mensajes de hoy en el mismo orden de precedencia (`Messages/MessageSupport.cs:78-88`) |
| `MarkChannelRead` | `messageId` → nulo o `Guid.Empty` → «El mensaje es obligatorio.» |
| `CreateAttachment` | `fileName` → `IsNullOrWhiteSpace` o más de 255 → «El nombre del archivo es obligatorio (máximo 255 caracteres).»; `contentType` → `!FileNames.IsValidContentType(recortado y en minúsculas)` → «El tipo de contenido no es válido (tipo/subtipo).»; `size` → nulo, menor que 1 o mayor que `AttachmentOptions.MaxSizeBytes` → «El tamaño debe estar entre 1 y {MaxSizeBytes} bytes.» |
| `SetSelfVoiceState` | `selfMute` → nulo → «Es obligatorio.»; `selfDeaf` → nulo → «Es obligatorio.» |

`ValidName(max)` equivale a `ValidationErrors.Name` (`Common/ApiResults.cs:44-52`): sobre el valor recortado (con `null` como vacío), si la longitud es 0 o mayor que `max`, «Debe tener entre 1 y {max} caracteres.»; si no, y contiene un carácter de control, «No puede contener caracteres de control.».

- Los validadores no normalizan los valores. El handler recorta y normaliza igual que hoy (`Trim()` de nombre, correo y contenido; `Trim().ToLowerInvariant()` del tipo de contenido) antes de persistir.
- Los validadores no consultan la base de datos. Solo `CreateInvite` (que recibe `TimeProvider`) y `CreateAttachment` (que recibe `IOptions<AttachmentOptions>`) reciben dependencias por constructor.

**Criterios de aceptación**

- Para cada fila hay una prueba de contrato (RF-11) con el cuerpo `errors` exacto que pasa con el código de hoy y con el migrado.
- Dado `{"name":" a\t "}` en `POST /api/servers`, entonces 201 con `name` = «a» (se recorta y el tabulador sale con el recorte, igual que hoy).
- Dado `{"name":"a\u0001b"}`, entonces 400 «No puede contener caracteres de control.».

### RF-07 Errores de validación que dependen del estado

Se responden en el handler con `ApiResults.Validation(campo, mensaje)`, equivalente a un `ValidationErrors` con una sola entrada:

| Slice | Clave | Mensaje | Cuándo |
|---|---|---|---|
| `Register` | `password` | «La contraseña no cumple los requisitos (mínimo 10 caracteres).» | `CreateAsync` falla por un motivo distinto de duplicado |
| `ChangeEmail` | `currentPassword` | «La contraseña no es correcta.» | `CurrentPassword.VerifyAsync` devuelve false |
| `ChangePassword` | `currentPassword` / `newPassword` | «La contraseña no es correcta.» / «La contraseña no cumple los requisitos (mínimo 10 caracteres).» | verificación / `ChangePasswordAsync` falla |
| `DeleteAccount` | `password` | «La contraseña no es correcta.» | verificación |
| `UpdateChannel` | `e2ee` | «El cifrado de extremo a extremo solo se aplica a canales de voz.» | `E2ee` no nulo y el canal no es de voz |
| `CreateMessage` | `attachmentIds` | «Algún adjunto no existe, no es tuyo, es de otro canal o ya se usó.» / «Algún adjunto no se ha subido o su tamaño no coincide con el declarado.» | consulta / `GetSizeAsync` |
| `EditMessage` | `content` | los de `MessageSupport.ContentError` | con `hasAttachments` leído de la base de datos |

**Criterios de aceptación**

- Hay una prueba de contrato nueva por fila, en `ValidationContractTests.cs`, que fija el cuerpo exacto (claves, mensajes y orden). Esto incluye el error de `GetSizeAsync` de `CreateMessage`: las pruebas de adjuntos existentes solo comprueban el código de estado y no sirven como contrato.
- Contraseña actual errónea en correo, contraseña y borrado: 400 con la clave indicada y el contador de fallos se incrementa como hoy (las pruebas de bloqueo de `AccountTests.cs` siguen en verde).

### RF-08 Datos de entrada del comando

- Valores de ruta (`serverId`, `channelId`, `messageId`, `userId`, `inviteId`, `attachmentId`, `id` y `code`) y de query (`before` y `limit`): parámetros del delegado de `Map`, con las mismas restricciones de ruta (`:guid`) y los mismos tipos, copiados al comando.
- Cuerpo: se enlaza con el record de petición actual (`CreateChannelRequest`, `RegisterRequest`…), con el mismo nombre y las mismas propiedades, y se copia campo a campo al comando. **Nunca** se enlaza un tipo que implemente `IBaseRequest` desde el cuerpo.
- Usuario autenticado: `Guid UserId` en el comando, obtenido en `Map` con `ClaimsPrincipal.GetUserId()` (`Common/ApiResults.cs:30-31`). Los endpoints anónimos (registro, login, refresh y logout) no lo llevan.
- Cookie de refresh: los handlers usan `IHttpContextAccessor` y las mismas funciones de cookie de hoy (`AuthEndpoints.cs:177-193`, movidas a `Auth/AuthSession.cs`).
- Avatar: `UploadAvatar.Command(UserId, Stream Body, long? ContentLength, string? ContentType)`, con `HttpRequest.Body`, `ContentLength` y `ContentType`.
- `CancellationToken`: el de la petición, pasado a `Send`.

**Criterios de aceptación**

- Una prueba de arquitectura recorre `EndpointDataSource` y comprueba que ningún `IAcceptsMetadata.RequestType` implementa `IBaseRequest`.
- Dado un cuerpo JSON con una propiedad `userId` o `serverId` añadida, entonces se ignora como hoy y el comando usa los valores de la ruta y del token.
- Las pruebas de cookies existentes (`AuthTests.cs` y `AccountTests.cs`) siguen en verde.

### RF-09 Utilidades compartidas

| Hoy | Destino |
|---|---|
| `ServerAccess.RequireAsync(db, serverId, principal, …)` | sobrecarga nueva `(db, serverId, Guid userId, …)`; la de `ClaimsPrincipal` se retira en el incremento 7 |
| `MessageSupport.RequireTextChannelAsync(…, principal, …)` | ídem |
| `MessageSupport.ValidateContent(ValidationErrors, …)` | `MessageSupport.ContentError(string? raw, bool hasAttachments)` → `(string Content, string? Error)`, pura |
| `MessageEndpoints.DefaultLimit` / `MaxLimit` | `MessageSupport.DefaultPageLimit` / `MaxPageLimit` |
| `ChannelEndpoints.ToResponse`, `MaxPosition`, `ChannelResponse` | `Channels/ChannelSupport.cs` |
| `ServerEndpoints.ToResponse`, `ServerRequest`, `ServerResponse` | `Servers/ServerSupport.cs` |
| `MemberEndpoints.Revocation`, `StageExpulsion`, `MemberResponse`, `ChangeRoleRequest` | `Servers/MembershipSupport.cs` |
| `InviteEndpoints.ConsumeAsync`, `AnnounceJoinAsync`, `ServerResultAsync`, `InviteResponse` | `Invites/InviteSupport.cs` |
| `AuthEndpoints.CookieName`, `CookiePath`, `StartSessionAsync`, `BuildResponse`, `ToResponse`, `SetRefreshCookie`, `DeleteRefreshCookie`, `InvalidCredentials` y los DTO de auth | `Auth/AuthSession.cs` |
| `AccountEndpoints.DeletedDisplayName`, `DeleteConfirmation`, `WrongPassword` | `Account/AccountSupport.cs` (`WrongPassword` con `ApiResults.Validation`) |
| `AvatarEndpoints.ReadBodyAsync`, `LockUserAsync`, `TooLarge`, `DeleteQuietlyAsync` | `Account/AvatarSupport.cs` |
| `ModerationSupport` (`Moderation/ModerationEndpoints.cs:20-35`) y `RequireVoiceTargetAsync` (`:131-144`) | `Moderation/ModerationSupport.cs` |
| `CurrentPassword`, `AvatarImages`, `FileNames` y `ObjectDeletionQueue` | sin cambios |

`MessageSupport` sigue siendo `public` con `NextId`, `MinIdAt` y `Compare`, que usan `MessageTests.cs:78` y `UnreadTests.cs:63-68,116`.

**Criterios de aceptación**

- Ningún archivo de un área llama a un `XxxEndpoints` de otra área.
- `RequireVoiceTargetAsync` lo usan los cuatro slices de voz de Moderación y su orden de comprobaciones es el de RF-05.

### RF-10 Retirada de lo que queda sin uso

- Se eliminan `ValidationErrors` (`Common/ApiResults.cs:34-55`), las sobrecargas de `ClaimsPrincipal` de RF-09 y los métodos privados de los antiguos `XxxEndpoints`.
- `ApiResults` conserva `NotFound`, `Forbidden`, `Unauthorized`, `Conflict` (las dos sobrecargas) y `BadRequest`, y gana `Validation(string field, string message)`.

**Criterios de aceptación**

- `grep -r "ValidationErrors" api/src` sin resultados.
- `dotnet build` sin advertencias (no queda código muerto que genere avisos).

### RF-11 Pruebas de contrato y de arquitectura nuevas

- `EndpointMapTests.cs`: inventario de todos los endpoints de `EndpointDataSource`, con:
  - método y patrón de ruta;
  - si exige autorización, o si es `AllowAnonymous`;
  - política de límite (`EnableRateLimitingAttribute.PolicyName`), o ninguna.

  Se compara con una lista literal de 49 filas, más `/health`, el webhook de LiveKit y el hub, tal como están hoy.
- `ValidationContractTests.cs`: cubre RF-03 a RF-07 con el cuerpo `errors` exacto (claves, mensajes y orden de claves), `status`, `title` y `type`, sin comparar `traceId`.
- `ValidationBehaviorTests.cs`: pruebas unitarias del behavior y de `RequestValidation`, sin base de datos.
- `ArchitectureTests.cs`: los criterios de RF-02 y RF-08.

**Criterios de aceptación**

- `EndpointMapTests` y `ValidationContractTests` se escriben en el incremento 1 y pasan **con el código actual** antes de migrar nada.
- Las cuatro clases pasan al final de cada incremento.

## Requisitos no funcionales

### RNF-01 Contrato HTTP idéntico

Rutas, métodos, restricciones de ruta, códigos, cabeceras (`Location` de los 201 y `Set-Cookie` de la cookie de refresh, con los mismos atributos), cuerpos de éxito, ProblemDetails (`title` y `detail` de `ApiResults`, extensión `servers` del 409), `RequireAuthorization`, `AllowAnonymous` y `RequireRateLimiting`. Los errores de enlace (JSON mal formado, tipos o enumerados inválidos) siguen respondiendo como hoy, porque el enlace no cambia y `ThrowOnBadRequest=false` (`Program.cs:257`) se mantiene.

**Criterios de aceptación**

- `EndpointMapTests` y `ValidationContractTests` en verde.
- Las pruebas existentes en verde sin modificaciones.
- El delegado de cada `Map` devuelve `Task<IResult>`, con `Send` genérico. Si devolviera `Task<object?>`, el `IResult` se serializaría como JSON; la prueba de arquitectura de RF-02 lo impide al exigir `IRequest<IResult>`.

### RNF-02 Dependencias y licencias

Solo `MediatR` 12.5.x (Apache-2.0), `FluentValidation` 12.x y `FluentValidation.DependencyInjectionExtensions` 12.x (Apache-2.0), con versión fija. No hay `Directory.Packages.props`: las versiones van en `Nexora.Api.csproj`. El proyecto de pruebas no añade paquetes, porque recibe los tipos de forma transitiva por la referencia de proyecto.

**Criterios de aceptación**

- `git diff` de los `.csproj` muestra solo esas tres líneas en `Nexora.Api.csproj`.
- La licencia de cada versión elegida se comprueba en nuget.org al implementar (`licenseExpression` = `Apache-2.0`).

### RNF-03 Transacciones, carreras y eventos

Cada handler conserva literalmente las transacciones, los `ExecuteUpdateAsync` y `ExecuteDeleteAsync` condicionales, el `SELECT … FOR UPDATE`, los `catch (DbUpdateException)`, el outbox (`VoiceCleanups`, `ObjectDeletions` y `MembershipRevocations` en la misma transacción) y el orden commit → `notifier.*` → `voice.TryNowAsync`. No hay `TransactionBehavior` ni `INotification`.

**Criterios de aceptación**

- Las pruebas de carreras y de revocación existentes (`RevocationTests`, `InviteTests`, `MessageTests`, `ModerationTests` y `VoiceRevocationTests`) en verde.
- La revisión del `supervisor` compara cada handler con el método original, línea a línea, en lo que toca a transacciones y eventos.

### RNF-04 Seguridad

- Los comandos con `UserId` o datos de ruta nunca se enlazan desde el cuerpo (RF-08).
- Los handlers no confían en datos del cliente que hoy se toman del token o de la ruta.

**Criterios de aceptación**

- La prueba de arquitectura de RF-08 está en verde.

### RNF-05 Privacidad y logs

- No hay behavior de log. Los mensajes y las categorías de log existentes no cambian: `ILogger<TokenService>` en el login, `ILogger<VoiceState>` en el token de voz, y las categorías literales `"Nexora.Api.Account.AccountEndpoints"` y `"Nexora.Api.Account.AvatarEndpoints"`.
- `ValidationBehavior` y `RequestValidation` no registran nada ni exponen `AttemptedValue`, porque los comandos llevan contraseñas.

**Criterios de aceptación**

- Las pruebas que inspeccionan logs con `CaptureLoggerProvider` (`Support/ApiFactory.cs:199-213`) siguen en verde.
- `node .githooks/scan-leaks.mjs --all` sin hallazgos.

### RNF-06 Sin coste adicional por petición

Los validadores no hacen consultas, ningún handler repite consultas de acceso y no se añaden viajes a la base de datos respecto a hoy.

**Criterios de aceptación**

- La revisión del `supervisor` confirma que cada handler hace las mismas consultas, en el mismo orden, que el método original.

### RNF-07 Lo que queda fuera de MediatR no cambia

`Realtime/ChatHub.cs`, `Voice/VoiceWebhook.cs`, los servicios en segundo plano y `/health` quedan sin cambios.

**Criterios de aceptación**

- `git diff --stat` no incluye esos archivos, salvo `Program.cs` para el registro de RF-02.

### RNF-08 Pruebas existentes intactas

Los 241 métodos de prueba existentes pasan sin modificarse en cada incremento. Si alguno necesitara un cambio, se detiene el trabajo y se consulta al usuario con la justificación.

**Criterios de aceptación**

- `git diff` no toca los archivos de prueba existentes; solo añade archivos nuevos.

### RNF-09 Documentación

`AGENTS.md` describe la estructura en slices: la fila `api/` de «Arquitectura prevista», el estado y una nota en «Convenciones» sobre cómo añadir un endpoint (archivo de slice, validador, `IValidateAfterAccess` si hay acceso previo, y registro en el compositor del área).

**Criterios de aceptación**

- `AGENTS.md` actualizado. El README no cambia, porque no describe la estructura interna de la API.
