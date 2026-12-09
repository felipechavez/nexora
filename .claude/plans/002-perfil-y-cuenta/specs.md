# Perfil de usuario y cuenta: especificaciones

Documentos relacionados: [intent.md](intent.md) · [plan.md](plan.md) · [tasks.md](tasks.md)

Cada requisito tiene un identificador, una descripción y criterios de aceptación (CA) comprobables. Donde aplica se usa la forma Dado/Cuando/Entonces. Las rutas de la API son relativas a `api/src/Nexora.Api/` y las de la web, a `web/`, salvo que se indique otra cosa. Todos los endpoints nuevos exigen autenticación (JWT) salvo que se indique lo contrario. Los errores usan ProblemDetails, como el resto de la API.

## Requisitos funcionales

### RF-01 Modelo, migración y DTO

- `Auth/User.cs` añade `DeletedAt` (`DateTimeOffset?`), `AvatarId` (`Guid?`) y `AvatarContentType` (`string?`, máx. 16). Migración `UserProfile` (`dotnet ef migrations add`) en `Data/Migrations/`.
- `UserResponse` (hoy `Guid Id, string DisplayName, string Email`, `Auth/AuthEndpoints.cs:16`) y `MemberResponse` (`Servers/MemberEndpoints.cs:11`) añaden solo `AvatarId` (`Guid?`). No se exponen `AvatarContentType`, `DeletedAt` ni la clave de objeto.
- Todos los sitios que construyen esas DTO incluyen `avatarId`: `MemberEndpoints.cs:32`, `Invites/InviteEndpoints.cs:156` (anuncio de unión), `AuthEndpoints.cs:156` (`Me`) y `:171` (`BuildResponse`).

**Criterios de aceptación**

- `dotnet ef migrations add UserProfile` genera una migración que solo añade las tres columnas, todas nulas.
- Dado un usuario sin avatar, entonces `GET /api/me` devuelve `avatarId: null`.
- Dado un usuario con avatar, entonces `GET /api/servers/{id}/members` y el evento `MemberJoined` traen su `avatarId`.
- Ninguna respuesta contiene `avatarContentType`, `deletedAt` ni `securityStamp`.
- Una prueba de la API (T-06) verifica `avatarId` en `me`, `members` y `MemberJoined`, y la ausencia de esos tres campos en el JSON de `me` y `members`.

### RF-02 Editar el nombre visible

`PATCH /api/me` con `{displayName}`.

| Caso | Respuesta |
|---|---|
| Correcto | 200 `UserResponse` |
| Nombre vacío o de más de 32 caracteres (`ValidationErrors.Name(…, 32)`) | 400 con el error en el campo `displayName` |
| Sin autenticar | 401 |

Tras guardar, se difunde el evento de tiempo real `UserUpdated` (ver RF-03).

**Criterios de aceptación**

- Dado un nombre válido, entonces `GET /api/me` devuelve el nombre nuevo y `members` lo refleja en cada servidor del usuario.
- Dado un nombre de 33 caracteres, entonces 400 y el nombre no cambia.

### RF-03 Evento `UserUpdated`

- `ChatEvents.UserUpdated` con carga `{userId, displayName, avatarId}`; `RealtimeEvents.cs` lo documenta junto al resto.
- Se envía a los grupos de todos los servidores del usuario (patrón de `PublishPresenceAsync`, `Realtime/RealtimeNotifier.cs:155-171`). Si el usuario no está en ningún servidor, se envía solo a sus propias conexiones.
- Lo emiten: `PATCH /api/me`, `PUT` y `DELETE /api/me/avatar`, y el borrado de cuenta.

**Criterios de aceptación**

- Dado un compañero de servidor conectado, cuando el usuario cambia su nombre, entonces el compañero recibe `UserUpdated` con el nombre nuevo.
- Dado un usuario conectado que no comparte servidor con el que renombra, entonces no recibe el evento.
- Dado un usuario sin servidores, entonces sus propias conexiones reciben el evento (prueba en T-10).

### RF-04 Cambiar el correo

`PUT /api/me/email` con `{email, currentPassword}`.

**Regla común de verificación de la contraseña actual** (RF-04, RF-05 y RF-07; un único helper compartido de `Account/`):

1. `IsLockedOutAsync(user)`: si la cuenta está bloqueada, responde el **mismo 400** que una contraseña errónea (sin revelar el bloqueo y sin llegar a comprobar la contraseña).
2. `CheckPasswordAsync(user, password)` explícito.
3. Si es errónea: `AccessFailedAsync(user)` (que aplica el bloqueo al llegar al umbral de Identity, 5 fallos con la configuración por defecto) y 400.
4. Si es correcta: `ResetAccessFailedCountAsync(user)` y se continúa.

Solo una contraseña **actual errónea** cuenta como fallo: un 400 por validación de otro campo (correo no válido, nueva contraseña que incumple la política, confirmación distinta de `ELIMINAR`) no llama a `AccessFailedAsync`. Nunca 401: el cliente lo tomaría por sesión caducada.

| Caso | Respuesta |
|---|---|
| Correcto | 200 `UserResponse` |
| Correo no válido (misma regla que el registro: ≤ 256 caracteres y `MailAddress`) | 400 en el campo `email` (no cuenta como fallo) |
| Contraseña actual errónea o cuenta bloqueada | 400 (regla común) |
| Correo ya registrado por otra cuenta | 409 con mensaje genérico |

Asigna `Email = UserName` y guarda con `users.UpdateAsync` (que actualiza también los campos normalizados).

**Criterios de aceptación**

- Dado un cambio correcto, entonces el login con el correo nuevo funciona y con el antiguo falla.
- Dado un correo ya usado, entonces 409 sin indicar de quién es, y el correo de la cuenta no cambia.
- Dados 5 intentos seguidos con la contraseña actual errónea, entonces la cuenta queda bloqueada (el login también falla) y el 6.º intento, aun con la contraseña correcta, da el mismo 400.
- Dado un acierto tras fallos previos, entonces el contador de fallos vuelve a cero.
- El correo nuevo se valida **antes** de llamar al helper de contraseña actual: un correo no válido da 400 sin tocar el contador de fallos (aunque la contraseña sea correcta); si el correo es válido y la contraseña es correcta, el contador se pone a cero.
- El correo no aparece en ningún log (RNF-02).

### RF-05 Cambiar la contraseña

`POST /api/auth/password` con `{currentPassword, newPassword}`. Ruta bajo `/api/auth` porque la cookie `nexora_refresh` usa `Path=/api/auth`; va en un grupo nuevo **autenticado** (el grupo actual es `AllowAnonymous`, `AuthEndpoints.cs:32`).

| Caso | Respuesta |
|---|---|
| Correcto | 200 `AuthResponse` con un access token nuevo |
| Contraseña actual errónea o cuenta bloqueada | 400 (regla común de RF-04) |
| Nueva contraseña que no cumple la política de Identity | 400 en el campo `newPassword`; **no** cuenta como fallo de la actual |
| Sin autenticar | 401 |

Efectos, en este orden:

1. Verifica la contraseña actual con el helper de la regla común de RF-04 (bloqueo, `CheckPasswordAsync`, `AccessFailedAsync` o `ResetAccessFailedCountAsync`). `ChangePasswordAsync` **por sí solo no cuenta fallos**, así que no puede ser la verificación.
2. Solo después llama a `ChangePasswordAsync`, que comprueba otra vez la actual, valida la nueva contra la política y rota el `SecurityStamp`.
3. Localiza la familia de la sesión actual por el hash de la cookie `nexora_refresh` (`FindActiveFamilyAsync`) y **revoca todas las demás**.
4. **Sin cookie o sin familia activa** (cookie ausente, caducada o ya revocada): revoca todas las familias y crea una nueva con su cookie (`IssueRefreshTokenAsync` y cookie nueva), de modo que la petición nunca deja la cuenta sin sesión ni conserva familias que no pudo identificar.
5. Desconecta las conexiones de SignalR (RNF-01) y devuelve `BuildResponse` con un access token nuevo (lleva el `sst` nuevo).

**Criterios de aceptación**

- Dado un cambio correcto, entonces el login con la contraseña antigua falla y con la nueva funciona.
- Dadas dos sesiones, cuando una cambia la contraseña, entonces el refresh de la otra falla y su JWT anterior da 401; la sesión que cambió sigue válida con el access token de la respuesta y conserva su cookie.
- Dado un JWT emitido antes del cambio, entonces la petición siguiente con él da 401.
- Dada una petición sin cookie `nexora_refresh`, entonces el cambio funciona, todas las familias anteriores quedan revocadas y la respuesta trae una cookie nueva cuyo refresh funciona.
- Dados 5 intentos con la contraseña actual errónea, entonces la cuenta queda bloqueada; dados 5 intentos con la actual correcta y una nueva que incumple la política, entonces la cuenta **no** se bloquea.

### RF-06 Cerrar todas las sesiones

`POST /api/auth/logout-all` → 204 (401 sin autenticar). Rota el stamp, revoca todas las familias de refresh (incluida la actual), borra la cookie (`DeleteRefreshCookie`) y desconecta SignalR.

**Criterios de aceptación**

- Dado un usuario con dos sesiones, cuando una llama al endpoint, entonces el refresh de ambas falla y sus JWT dan 401.
- Dado el hub conectado, entonces la conexión se cierra (RNF-01).

### RF-07 Borrar la cuenta

`POST /api/auth/delete-account` con `{password, confirmation}`.

| Caso | Respuesta |
|---|---|
| Correcto | 204 |
| Contraseña errónea o cuenta bloqueada (regla común de RF-04) | 400 |
| `confirmation` distinto de `ELIMINAR` (con la contraseña correcta) | 400 en el campo `confirmation`; no cuenta como fallo |
| El usuario es Owner de algún servidor | 409 con `{servers:[{id,name}]}` en extensiones del ProblemDetails; no se modifica nada |

Antes de la transacción se verifica la contraseña con el helper de la regla común de RF-04. Dentro de una transacción con `FOR UPDATE` sobre la fila del usuario:

1. Si es Owner de algún servidor, 409.
2. **Captura `serverIds`** (los servidores de los que es miembro) antes de borrar las membresías.
3. Por cada servidor: `MemberEndpoints.Revocation` y `VoiceCleanup.RemoveUser` (patrón de `Leave`, `Servers/MemberEndpoints.cs:106-127`).
4. `ExecuteDelete` de `Members`, `ChannelReadStates`, `VoiceMutes` (por `UserId`), `Invites` (por `CreatedById`) y `RefreshTokens`.
5. Punto de extensión para el avatar: aquí se encola la clave del avatar en `ObjectDeletionQueue` (se implementa en T-14/T-15, donde existe el avatar; ver RF-08). En el incremento 1 el paso existe vacío y comentado.
6. Anonimiza la fila con EF directo, con estos campos **explícitos**: `Email`, `NormalizedEmail`, `UserName`, `NormalizedUserName`, `PasswordHash` y `PhoneNumber` a null; `DisplayName` = «Usuario eliminado»; `SecurityStamp` y `ConcurrencyStamp` nuevos; `LockoutEnd` = máximo; `AvatarId` y `AvatarContentType` a null; `DeletedAt` = ahora.

Después del commit: `UserUpdated` con `PublishUserUpdatedAsync(userId, serverIds)` (los `serverIds` capturados: tras borrar las membresías ya no se pueden consultar y los compañeros no lo recibirían), `MemberLeftAsync` por servidor, `voice.TryNowAsync`, desconexión de SignalR y un log solo con el ID.

**Criterios de aceptación**

- Dado un Owner, entonces 409 con la lista de sus servidores y la cuenta sigue intacta.
- Dado un borrado correcto, entonces: el login falla, el refresh falla, `GET /api/me` da 401 y la fila queda anonimizada (los seis campos citados a null, no solo el correo).
- Dado un mensaje del usuario, entonces sigue en el canal con el autor «Usuario eliminado».
- Dado otro miembro conectado, entonces recibe `UserUpdated` (por los `serverIds` capturados) y `MemberLeft`.
- Dado el mismo correo y una invitación válida (el registro la exige salvo para el primer usuario de la comunidad), entonces se puede volver a registrar.
- Dados 5 intentos con la contraseña errónea, entonces la cuenta queda bloqueada y el borrado sigue dando 400.
- Dado un borrado concurrente con una petición con FK al usuario (por ejemplo, enviar un mensaje), entonces no queda ninguna membresía huérfana ni un Owner sin cuenta (el `FOR UPDATE` serializa; tras el commit se repite el borrado de membresías).

### RF-08 Subir y quitar el avatar

`PUT /api/me/avatar`. El cuerpo es la imagen sin envolver (no multipart), con su `Content-Type`.

| Caso | Respuesta |
|---|---|
| PNG, JPEG o WebP válidos de ≤ 512 KB (`AvatarOptions.MaxSizeBytes`) | 200 `UserResponse` con el `avatarId` nuevo |
| Tipo no admitido (GIF, SVG u otro), bytes que no coinciden con el tipo declarado, o cuerpo vacío | 400 |
| Cuerpo mayor que el máximo | 413 |

- El tipo se comprueba por bytes mágicos (`Account/AvatarImages.Detect`), no por la cabecera. GIF y SVG se rechazan.
- Clave de objeto `avatars/{userId:N}/{avatarId:N}`, con un `avatarId` nuevo en cada subida (la URL cambia y no se sirve una imagen en caché).
- El avatar anterior se encola para borrar en `ObjectDeletionQueue` y se emite `UserUpdated`.

`DELETE /api/me/avatar` → 200 `UserResponse` (igual que `PUT`, para que el cliente actualice con la respuesta): pone `AvatarId` y `AvatarContentType` a null, encola la clave y emite `UserUpdated`.

**Borrado de cuenta con avatar.** El borrado de cuenta (RF-07) encola la clave `avatars/{userId:N}/{avatarId:N}` del avatar vigente. Para claves sueltas, `ObjectDeletionQueue` gana una sobrecarga `EnqueueAsync(db, IEnumerable<string> keys, now, ct)` (la actual recibe un `IQueryable<string>`, `Attachments/AttachmentCleanupService.cs:11`); alternativa equivalente: un `Select` sobre `Users` antes de anonimizar. La clave se obtiene **antes** de poner `AvatarId` a null.

Ambos con la política de límite `account` (RNF-03).

**Criterios de aceptación**

- Dados un PNG, un JPEG y un WebP válidos, entonces 200 y `avatarId` no nulo.
- Dados bytes falsos con `Content-Type: image/png`, un GIF y un SVG, entonces 400.
- Dado un cuerpo de 512 KB + 1 byte, entonces 413.
- Dada una segunda subida, entonces el `avatarId` cambia y la clave anterior queda encolada para borrar.
- Dado `DELETE`, entonces 200 con `avatarId` null, la clave queda encolada y se difunde `UserUpdated`.
- Dado un usuario con avatar que borra su cuenta, entonces la clave del avatar queda en `ObjectDeletions`.

### RF-09 Leer el avatar

`GET /api/users/{id}/avatar` → 200 `{url, expiresAt}` o 404.

- La URL es una URL S3 prefirmada (`DownloadUrlMinutes` = 60), con el patrón de `AttachmentEndpoints.Download` y `CreateDownloadUrl`.
- Solo para uno mismo o para compañeros de al menos un servidor. A cualquier otro usuario, y si no hay avatar o la cuenta está borrada, 404 (sin distinguir los casos).
- La CSP no cambia: la URL prefirmada se sirve desde el mismo origen que usan ya los adjuntos.

**Criterios de aceptación**

- Dado el dueño y un compañero de servidor, entonces reciben la URL.
- Dado un extraño (sin servidor en común), entonces 404, igual que si el usuario no tiene avatar.
- Dado `expiresAt`, entonces es posterior a la hora actual en unos 60 minutos.

### RF-10 Página «Configuración de usuario»

- El avatar del rail pasa a ser un `NavLink to="/settings"` con `aria-label="Configuración de usuario"` y `title`.
- Se mantienen el texto oculto «Sesión de {nombre}» dentro de `.rail-user` y el botón «Salir» (RNF-04).
- `pages/UserSettingsPage.tsx`: `<nav aria-label="Secciones de configuración">` y `<Outlet/>`. Rutas en `App.tsx`: `/settings` con las subrutas `account` (índice), `voice`, `desktop`, `notifications`, `sessions` y `danger`.
- La sección Escritorio solo aparece en el menú y como ruta si `isDesktop()`.
- El título de la página es «Configuración de usuario». Ningún enlace ni título contiene «Ajustes».
- `SettingsPage.tsx` (ajustes de **servidor**) deja de mostrar `DesktopSection` (import en la línea 10 y uso en la 372). El componente pasa intacto a la subruta `desktop` (conserva `data-testid="desktop-settings"`).

**Criterios de aceptación**

- Dado el rail, cuando se pulsa el avatar, entonces se abre `/settings/account`.
- Dado un navegador (no escritorio), entonces el menú no tiene «Escritorio».
- Dado `isDesktop()`, entonces el menú tiene «Escritorio» y la ruta `/settings/desktop` muestra `desktop-settings`.
- Dada la página de ajustes de un servidor, entonces ya no contiene `desktop-settings`.
- Dado `/settings` sin subruta, entonces se muestra Mi cuenta.

### RF-11 Sección Mi cuenta

`web/src/account/AccountSection.tsx`:

- Avatar con vista previa en canvas, «Cambiar avatar» y «Quitar avatar».
- Formularios de nombre visible, correo (con contraseña actual) y contraseña (actual, nueva y confirmación).
- `avatarImage.ts`: recorte cuadrado de 256 px, a WebP o a PNG si el navegador no lo soporta. Rechaza archivos de más de 10 MB antes de decodificar y los que no sean imagen.
- **Decodificación compatible con la CSP:** `createImageBitmap(file)` y dibujo en `canvas`; nunca `<img src="blob:…">` ni `data:`, porque `img-src` es `'self' https://{$S3_DOMAIN}` y no admite `blob:` ni `data:` (`infra/Caddyfile:70` y `:75`). La vista previa del avatar elegido también se pinta en el `canvas`, no en un `<img>`.
- Los errores de campo se muestran con `Field` y `Alert`; el 409 del correo se muestra como mensaje genérico.
- Tras guardar, el `AuthContext` se actualiza sin recargar. `UserResponse` (respuestas de perfil, correo y avatar) incluye el correo y se aplica tal cual; en cambio el evento `UserUpdated` no lo trae, por lo que `updateUser` **fusiona parcialmente** (`displayName`, `avatarId`) y conserva el resto del usuario, en particular el correo.
- `accountApi.changePassword` llama a `setAccessToken` con el token nuevo de la respuesta, igual que `startSession` (`api/client.ts:8-11`); sin ello, la sesión que cambió la contraseña seguiría usando un JWT con el stamp antiguo y recibiría 401.

**Criterios de aceptación**

- Dado un nombre cambiado, entonces el texto «Sesión de …» y el pie de la barra lateral lo reflejan sin recargar.
- Dada una imagen de 4000×3000 px, entonces la subida es un cuerpo de ≤ 512 KB y 256×256 px.
- Dado un archivo de más de 10 MB o que no es imagen, entonces se rechaza en el cliente con un mensaje y no se hace ninguna petición.
- Dada una contraseña actual errónea, entonces se muestra el error en el campo y la sesión **no** se cierra (la API responde 400, no 401).
- Dado un cambio de contraseña correcto, entonces la sesión sigue activa con el token nuevo (la petición siguiente no da 401).
- Dado `updateUser({displayName, avatarId})`, entonces el correo del usuario en el contexto no cambia.
- Dada la decodificación de una imagen, entonces no se crea ningún `<img>` ni se usa una URL `blob:`/`data:` (sin errores de CSP).

### RF-12 Secciones Voz y audio, Escritorio y Notificaciones

- **Voz y audio** (`VoiceSection.tsx`): selectores de micrófono y salida con `Room.getLocalDevices`, `loadDevice` y `saveDevice` de `voice/devices.ts`; la salida solo si `supportsOutputSelection()`. Si hay llamada activa, el cambio se aplica con `useVoice().setDevice`.
- **Escritorio**: el componente `DesktopSection` existente, sin cambios de comportamiento.
- **Notificaciones** (`NotificationsSection.tsx`): estado de `useUnread().notificationPermission` y botón que llama a `requestNotifications`. El botón de `ServerView.tsx:246-250` se mantiene.

**Criterios de aceptación**

- Dado un cambio de dispositivo, entonces se guarda en `localStorage` con la misma clave que usa el panel de voz.
- Dada una llamada activa, cuando se cambia el micrófono, entonces se aplica a la llamada sin cortarla.
- Dado el permiso `denied`, entonces la sección lo explica y no ofrece el botón.

### RF-13 Secciones Sesiones y Zona de peligro

- **Sesiones** (`SessionsSection.tsx`): botón «Cerrar todas las sesiones» con `ConfirmDialog`; tras confirmar llama a `logoutAll` y la app vuelve a `/login`.
- **Zona de peligro** (`DangerZoneSection.tsx`), con las clases `.danger-zone` y `button.danger`:
  - Los servidores propios salen de `useServers()` con `role === "Owner"`.
  - Si hay alguno: lista con enlaces a sus ajustes (`/servers/{id}/settings`) y el botón de borrar **desactivado** con el motivo visible.
  - Si no hay: campos de contraseña y de confirmación (`ELIMINAR`), y el botón se habilita solo con la confirmación exacta.
  - Ante un 409 de la API, vuelve a cargar los servidores y muestra la lista devuelta.
  - Tras borrar, la sesión local se limpia y se va a `/login`.

**Criterios de aceptación**

- Dado un Owner, entonces el botón está desactivado y aparecen sus servidores con enlaces.
- Dado un usuario sin servidores propios, cuando escribe `ELIMINAR` y su contraseña, entonces se habilita el botón y la cuenta se borra.
- Dado `eliminar` en minúsculas o con espacios, entonces el botón sigue desactivado.
- Dado un 409 (cambió su rol desde otro dispositivo), entonces se muestra la lista sin cerrar sesión.

### RF-14 Avatar en la interfaz

- `components/Avatar.tsx`: muestra la imagen o la inicial; acepta `children` (punto de presencia); vuelve a la inicial si la imagen falla.
- `profile/avatarCache.ts`: caché por `userId:avatarId`; no repite peticiones simultáneas; vuelve a pedir la URL cuando quedan menos de 60 s para que caduque; valida la URL con `safeHttpUrl` (`chat/content.ts:22`).
- Sitios que usan `Avatar` (hoy pintan la inicial):

| Sitio | Archivo:línea actual |
|---|---|
| Rail | `src/pages/AppLayout.tsx:116` |
| Perfil al pie de la barra lateral | `src/pages/ServerView.tsx:98-112` |
| Pila de avatares de la cabecera | `src/pages/ServerView.tsx:284` (`.stack-avatar`) |
| Cajón de miembros | `src/pages/MembersDrawer.tsx:18` |
| Mensajes | `src/chat/MessageItem.tsx:90` |
| Participantes de voz | `src/voice/VoiceParticipants.tsx:85` |

- En los mensajes, el avatar sale de la lista de miembros; los ex-miembros (y los usuarios eliminados) se quedan con la inicial.
- En voz, `VoiceParticipants` recibe `profileOf(userId)`, construida desde los miembros, que devuelve `{displayName, avatarId}`. Se usa para el avatar **y** para el texto del nombre y los `aria-label` de la fila (p. ej. «Silenciar a …», «Ver a …»): el `displayName` guardado en el estado de voz de Redis se fija al unirse y queda desfasado tras un renombrado. Si el usuario no está en la lista de miembros, se usa el nombre del estado de voz.
- Los avatares son decorativos (`aria-hidden`): el nombre accesible sigue siendo el texto.

**Criterios de aceptación**

- Dado un usuario con avatar, entonces se ve la imagen en los seis sitios.
- Dada una imagen que falla al cargar, entonces se muestra la inicial.
- Dado un participante de voz cuyo usuario se renombró después de unirse, entonces la fila (texto y `aria-label`) muestra el nombre nuevo de los miembros, no el del estado de voz.
- Dadas 20 filas del mismo usuario, entonces se hace una sola petición de URL.
- Dada una URL a punto de caducar, entonces se vuelve a pedir antes de usarla.
- Dada una URL con esquema que no sea `http` o `https`, entonces se descarta y se muestra la inicial.

### RF-15 `UserUpdated` en el cliente

- `realtime/events.ts` declara `UserUpdated`.
- `AppLayout` actualiza al propio usuario (`updateUser`) cuando el evento es suyo (así se enteran sus otras pestañas).
- `ServerView` actualiza `members` con `members.setData`.
- `ChatChannel` aplica la acción `renameAuthor` en `chat/messages.ts` (`listReducer`, línea 72) a los mensajes cargados.
- `realtime/client.ts`: un 401 al negociar la conexión fuerza `refreshSession()`; si falla, la sesión se cierra.

**Criterios de aceptación**

- Dado un compañero conectado, cuando un usuario cambia su nombre o avatar, entonces ve el cambio en el cajón, los mensajes y la voz sin recargar.
- Dado un `UserUpdated` del propio usuario, entonces `AppLayout` llama a `updateUser` y el rail muestra el nombre y avatar nuevos (prueba de `AppLayout`, que también comprueba que el enlace del rail apunta a `/settings` con `aria-label="Configuración de usuario"`).
- Dado un `UserUpdated` de un miembro, entonces `ServerView` actualiza su fila en `members` (prueba de `ServerView`/miembros).
- Dada una conexión abortada por cambio de stamp, cuando el cliente reintenta y recibe 401, entonces refresca la sesión; si el refresh falla, va a `/login`.

## Requisitos no funcionales

### RNF-01 Invalidación de sesiones y SignalR

- El access token lleva el claim `sst` = `TokenService.Hash(SecurityStamp)` (`Auth/TokenService.cs:45`).
- `Auth/SessionValidator.cs` (nuevo), llamado desde `OnTokenValidated` (`Program.cs`, `JwtBearerEvents` en la línea 178), lee `SecurityStamp` y `DeletedAt` por clave primaria. Si el claim falta, el stamp no coincide o la cuenta está borrada, la petición falla con 401.
- `RotateAsync` falla si la cuenta tiene `DeletedAt`.
- Nuevos métodos de `TokenService`: `FindActiveFamilyAsync(presented, userId)`, `RevokeAllAsync(userId, exceptFamily)` y `DeleteAllAsync(userId)`.
- SignalR: `RealtimeState` guarda `Abort` y el stamp por conexión (hoy solo `LocalConnection(UserId, Aborted)`, `Realtime/RealtimeState.cs:24`). `RealtimeNotifier.DisconnectUserAsync` aborta de inmediato las conexiones de la instancia local; `GroupReconciliationService` aborta en las demás instancias las que tengan un stamp que ya no vale.

**Criterios de aceptación**

- Dado un JWT sin `sst`, entonces 401.
- Dado un JWT con el stamp anterior (tras cambiar la contraseña, cerrar todas las sesiones o borrar la cuenta), entonces 401.
- Dado un hub conectado, cuando se rota el stamp, entonces la conexión local se cierra en el acto y las de otra instancia, en la siguiente reconciliación.
- Los tokens generados a mano en `JwtValidationTests.cs:21-38` y `HubResilienceTests.cs:108` incluyen `sst` y siguen verdes.
- Un access token válido emitido tras iniciar sesión funciona con normalidad (sin 401 espurios).

### RNF-02 Privacidad y logs

- No se registran correos, contraseñas, tokens ni el contenido de los avatares. Los usuarios se identifican por su ID.
- Las respuestas incluyen solo los campos necesarios (RF-01).
- Datos ficticios en pruebas y documentación (`usuario@example.com`).
- El 409 por correo duplicado es genérico; el riesgo residual de enumeración lo limitan la contraseña obligatoria y el límite `account`.

**Criterios de aceptación**

- Una prueba captura los logs con `CaptureLoggerProvider` (`api/tests/Nexora.Api.Tests/Support/ApiFactory.cs:198-213`) durante cambio de correo, de contraseña y borrado de cuenta, y comprueba que no contienen el correo (ni el antiguo ni el nuevo) ni las contraseñas usadas.
- `node .githooks/scan-leaks.mjs --all` limpio.

### RNF-03 Límites de uso

- Política de límite por usuario `account`: 10 peticiones por 60 s (`AccountPermitLimit` y `AccountWindowSeconds` en `RateLimitingOptions`, `Common/Options.cs`; registrada con `AddUserPolicy` en `Program.cs`, junto a `voice-state`).
- Se aplica a los endpoints de contraseña, correo, cierre de sesiones, borrado y avatar (`PUT`/`DELETE`). El `GET` del avatar no la usa.
- Es desactivable con `RateLimiting:Enabled=false` (solo local y pruebas), como el resto.
- Una contraseña actual errónea siempre devuelve 400 y cuenta para el bloqueo de Identity: la fuerza bruta con un JWT robado la limitan ambos.

**Criterios de aceptación**

- Dadas 11 peticiones en 60 s de un mismo usuario, entonces la 11.ª da 429. La prueba usa una `ApiFactory` propia con `RateLimiting:Enabled=true` (patrón de `AuthTests.cs:260-279`).
- Dada la `ApiFactory` normal de las pruebas (límite desactivado), entonces no hay 429.

### RNF-04 Contrato de pruebas e2e

Se conservan sin cambios los selectores existentes. Los que condicionan este cambio:

| Elemento | Dónde vive hoy | Prueba que lo usa |
|---|---|---|
| `.rail-user` con el nombre visible (texto oculto «Sesión de …») | `src/pages/AppLayout.tsx:115-117` | `e2e/sesion.spec.ts:8` |
| Botón «Salir» | `src/pages/AppLayout.tsx:118-129` | `e2e/sesion.spec.ts:51` |
| Enlace «Ajustes» (por subcadena) | `src/pages/ServerView.tsx:206` (`aria-label="Ajustes"`, cabecera de la barra lateral) | `e2e/flujos.spec.ts:29`, `e2e/capturas.spec.ts:53` |
| `desktop-settings` | `src/desktop/DesktopSection.tsx` | sin prueba directa; se conserva por contrato |

- El enlace nuevo se llama «Configuración de usuario» y no contiene «Ajustes» (decisión por defecto de [intent.md](intent.md)).
- No se cambia ninguna e2e existente; solo se añade `e2e/perfil.spec.ts` (T-31).
- `AuthContext.test.tsx` conserva el botón «Salir» de su propia prueba.

**Criterios de aceptación**

- `e2e/sesion.spec.ts`, `e2e/flujos.spec.ts` y `e2e/capturas.spec.ts` pasan sin modificar.
- `getByRole("link", { name: "Ajustes" })` encuentra un único enlace en la página de un servidor.

### RNF-05 Accesibilidad

- El menú es un `nav` con nombre accesible «Secciones de configuración» y la sección actual lleva `aria-current="page"`.
- Todo botón de icono tiene nombre accesible y `title`.
- Los campos usan `Field` (label asociado y errores con `aria-describedby`); los mensajes de resultado usan `Alert` (`role="alert"`/`status`).
- Los diálogos de confirmación usan `ConfirmDialog`/`Modal` (foco atrapado, Escape y retorno del foco).
- `:focus-visible` y `prefers-reduced-motion` como el resto de la aplicación.

**Criterios de aceptación**

- Dado el recorrido con teclado de toda la configuración, cuando se tabula, entonces cada control es alcanzable y muestra el contorno lima.
- Dado un `ConfirmDialog` abierto, cuando se pulsa Escape, entonces se cierra y el foco vuelve al botón que lo abrió.

### RNF-06 Restricciones

- Sin paquetes NuGet ni npm nuevos. La redimensión usa `canvas`.
- La CSP (`infra/Caddyfile:75`: `img-src 'self' https://{$S3_DOMAIN}`, sin `blob:` ni `data:`) y `infra/` no cambian; `desktop/` solo cambia en su README.
- La política `account` y el claim `sst` se documentan en el README (T-32).
- `dotnet build api/Nexora.slnx`, `dotnet test api/Nexora.slnx` (con Docker), y desde `web/` `npm run build`, `npm run lint` y `npm test` en verde.
- `node .githooks/scan-leaks.mjs --all` limpio.

**Criterios de aceptación**

- `git diff` de `web/package.json`, `web/package-lock.json` y de los `.csproj` vacío.
- `git diff --stat` sin archivos en `infra/` y, en `desktop/`, solo `desktop/README.md`.
