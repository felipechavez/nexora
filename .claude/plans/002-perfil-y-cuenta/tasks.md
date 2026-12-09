# Perfil de usuario y cuenta: tareas

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [plan.md](plan.md)

Rutas de la API relativas a `api/src/Nexora.Api/`, las de pruebas de la API a `api/tests/Nexora.Api.Tests/` y las de la web a `web/`, salvo que se indique otra cosa. Estado: los incrementos 1 (API de cuenta), 2 (API del avatar) y 3 (configuración de usuario en la web) están hechos y revisados, el incremento 4 (avatar en todos los sitios, T-26 a T-30) está hecho y revisado; el incremento 5 (e2e y documentación, T-31 a T-34) está hecho y revisado: los cinco incrementos están hechos y revisados. Nota: la e2e completa pasó 74/74 sin carga; `miembros.spec.ts:5` y `sesion.spec.ts:44` son intermitentes bajo carga y anteriores a este trabajo (recargan sin esperar la respuesta del PATCH). Verificación común: en la API, `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx` (con Docker); en la web, `npm run build`, `npm run lint`, `npm test` y la e2e relacionada. Los mensajes de commit siguen Conventional Commits y no llevan atribución a IA; los ejecuta el usuario.

## 1. API de cuenta

- [x] **T-01** Modelo y migración `UserProfile`. Nota: el manifiesto de herramientas quedó en `dotnet-tools.json` en la raíz del repositorio porque `dotnet new tool-manifest` lo crea ahí.
  - Requisitos: RF-01.
  - Archivos: `Auth/User.cs`, `Data/NexoraDbContext.cs`, `Data/Migrations/*_UserProfile*.cs` y `NexoraDbContextModelSnapshot.cs`.
  - Dependencias: `dotnet-ef` **no está instalado** (ni local ni global): instalarlo antes (ver Riesgos de [plan.md](plan.md)); la instalación la aprueba o la hace el usuario.
  - Hecho cuando: la migración solo añade `DeletedAt`, `AvatarId` y `AvatarContentType` (máx. 16), todas nulas, y el snapshot está actualizado; `dotnet build` verde.
- [x] **T-02** `TokenService`: claim `sst`, `FindActiveFamilyAsync`, `RevokeAllAsync`, `DeleteAllAsync` y `RotateAsync` que falla con `DeletedAt`.
  - Requisitos: RNF-01, RF-05, RF-06, RF-07.
  - Archivos: `Auth/TokenService.cs`.
  - Dependencias: T-01.
  - Hecho cuando: el access token lleva `sst` = `Hash(SecurityStamp)`; los métodos nuevos tienen prueba (familia de la cookie, revocar salvo una, borrar todas) y un refresh de una cuenta borrada falla.
- [x] **T-03** `SessionValidator` y `OnTokenValidated`; ajuste de los tokens hechos a mano en las pruebas.
  - Requisitos: RNF-01.
  - Archivos: `Auth/SessionValidator.cs` (nuevo), `Program.cs` (`JwtBearerEvents`), `api/tests/Nexora.Api.Tests/JwtValidationTests.cs` (líneas 21-38), `HubResilienceTests.cs` (línea 108).
  - Dependencias: T-02.
  - Hecho cuando: un token sin `sst` o con stamp viejo da 401, uno de una cuenta borrada da 401 y las pruebas existentes de JWT y del hub siguen verdes.
- [x] **T-04** Política de límite `account` (10 por 60 s).
  - Requisitos: RNF-03.
  - Archivos: `Common/Options.cs` (`AccountPermitLimit`, `AccountWindowSeconds`), `Program.cs` (`AddUserPolicy("account", …)`).
  - Dependencias: ninguna.
  - Hecho cuando: la 11.ª petición en 60 s de un usuario da 429 y con `RateLimiting:Enabled=false` no hay límite (la prueba está en T-10, con una `ApiFactory` con `RateLimiting:Enabled=true`).
- [x] **T-05** Tiempo real: `UserUpdated`, `PublishUserUpdatedAsync`, `DisconnectUserAsync`, `Abort` y stamp por conexión y reconciliación.
  - Requisitos: RF-03, RNF-01.
  - Archivos: `Realtime/RealtimeEvents.cs`, `Realtime/RealtimeNotifier.cs`, `Realtime/RealtimeState.cs`, `Realtime/ChatHub.cs`, `Realtime/GroupReconciliationService.cs`.
  - Dependencias: T-03.
  - Hecho cuando: el evento llega a compañeros y no a extraños; sin servidores llega a las conexiones propias; `DisconnectUserAsync` cierra la conexión local y la reconciliación cierra las de stamp obsoleto.
- [x] **T-06** `avatarId` en las DTO y visibilidad de utilidades.
  - Requisitos: RF-01.
  - Archivos: `Auth/AuthEndpoints.cs` (`UserResponse`, líneas 156 y 171; `BuildResponse` y `DeleteRefreshCookie` a `internal`), `Servers/MemberEndpoints.cs` (`MemberResponse`, línea 32), `Invites/InviteEndpoints.cs` (línea 156), `Common/ApiResults.cs` (sobrecarga de `Conflict` con extensiones).
  - Dependencias: T-01.
  - Hecho cuando: `me`, `members` y `MemberJoined` traen `avatarId`, y una prueba nueva (en `AuthTests.cs` y en las pruebas de miembros o invitaciones) lo verifica y comprueba que el JSON de `me` y `members` no contiene `avatarContentType`, `deletedAt` ni `securityStamp`; las pruebas existentes siguen verdes.
- [x] **T-07** Helper común de contraseña actual, `PATCH /api/me` y `PUT /api/me/email`.
  - Requisitos: RF-02, RF-04, RNF-02, RNF-03.
  - Archivos: `Account/CurrentPassword.cs` (nuevo: `IsLockedOutAsync`, `CheckPasswordAsync`, `AccessFailedAsync` solo si es errónea y `ResetAccessFailedCountAsync` si acierta), `Account/AccountEndpoints.cs` (nuevo), `Program.cs` (mapeo).
  - Dependencias: T-04, T-05, T-06.
  - Hecho cuando: cumplen los CA de RF-02 y RF-04 (bloqueado → el mismo 400; 5 fallos bloquean; un correo inválido no suma fallos; 409 genérico) y no registran el correo.
- [x] **T-08** `POST /api/auth/password` y `POST /api/auth/logout-all`.
  - Requisitos: RF-05, RF-06, RNF-01, RNF-03.
  - Archivos: `Account/AccountEndpoints.cs` (grupo `/api/auth` autenticado nuevo).
  - Dependencias: T-02, T-05, T-07.
  - Hecho cuando: cumplen los CA de RF-05 y RF-06. La contraseña se verifica primero con el helper de T-07 y solo después se llama a `ChangePasswordAsync`; una nueva fuera de política no suma fallos; sin cookie o familia se revocan todas las familias y se crea una nueva con cookie; las demás sesiones caen, la actual sigue y el hub se cierra. Prueba incluida de que 5 contraseñas actuales erróneas bloquean la cuenta en este endpoint.
- [x] **T-09** `POST /api/auth/delete-account`.
  - Requisitos: RF-07, RNF-01, RNF-02.
  - Archivos: `Account/AccountEndpoints.cs`.
  - Dependencias: T-08.
  - Hecho cuando: cumple los CA de RF-07: contraseña verificada con el helper de T-07 (5 fallos bloquean), 409 de Owner con la lista, `serverIds` capturados antes de borrar las membresías y pasados a `PublishUserUpdatedAsync(userId, serverIds)`, anonimización explícita de `Email`, `NormalizedEmail`, `UserName`, `NormalizedUserName`, `PasswordHash` y `PhoneNumber` a null, limpieza de voz, eventos tras el commit y log solo con el ID. Deja un punto de extensión comentado para encolar el avatar (se completa en T-14/T-15).
- [x] **T-10** Pruebas de la API de cuenta.
  - Requisitos: RF-02 a RF-07, RNF-01 a RNF-03.
  - Archivos: `api/tests/Nexora.Api.Tests/AccountTests.cs` (nuevo).
  - Dependencias: T-07 a T-09.
  - Hecho cuando: cubren renombrar y su evento (compañeros sí, extraños no, y un usuario sin servidores lo recibe en sus propias conexiones), correo, contraseña y sesiones, bloqueo tras 5 fallos en correo, contraseña y borrado, cerrar todas las sesiones con el hub cerrado, el borrado completo (los seis campos anonimizados; volver a registrar el correo **con una invitación**, porque `Register` la exige salvo al primer usuario), un token sin `sst`→401, logs sin correo ni contraseñas con `CaptureLoggerProvider` (`Support/ApiFactory.cs:198-213`) y la 11.ª petición `account` → 429 con una `ApiFactory` con `RateLimiting:Enabled=true` (patrón de `AuthTests.cs:260-279`); `dotnet test api/Nexora.slnx` verde.
- [x] **T-11** Revisión del supervisor del incremento 1.
  - Requisitos: RF-01 a RF-07, RNF-01 a RNF-03.
  - Archivos: ninguno (revisión).
  - Dependencias: T-01 a T-10.
  - Hecho cuando: informe `APROBADO` o `CAMBIOS REQUERIDOS`.

## 2. API del avatar

- [x] **T-12** `AvatarOptions` y `IObjectStorage.PutAsync`.
  - Requisitos: RF-08, RF-09.
  - Archivos: `Attachments/ObjectStorage.cs`, `appsettings.json` (si procede), `Program.cs` (registro de opciones).
  - Dependencias: T-11.
  - Hecho cuando: `PutAsync` escribe y la prueba de almacenamiento existente sigue verde; `MaxSizeBytes` = 512 KB y `DownloadUrlMinutes` = 60.
- [x] **T-13** `AvatarImages.Detect`.
  - Requisitos: RF-08.
  - Archivos: `Account/AvatarImages.cs` (nuevo), `api/tests/Nexora.Api.Tests/AvatarImagesTests.cs` (nuevo).
  - Dependencias: ninguna.
  - Hecho cuando: reconoce PNG, JPEG y WebP por bytes mágicos y rechaza GIF, SVG, vacío y cuerpos truncados.
- [x] **T-14** `PUT` y `DELETE /api/me/avatar`, `GET /api/users/{id}/avatar` y avatar en el borrado de cuenta.
  - Requisitos: RF-07, RF-08, RF-09, RNF-03.
  - Archivos: `Account/AvatarEndpoints.cs` (nuevo), `Program.cs` (mapeo), `Attachments/AttachmentCleanupService.cs` (sobrecarga `ObjectDeletionQueue.EnqueueAsync(db, IEnumerable<string> keys, now, ct)` para claves sueltas), `Account/AccountEndpoints.cs` (rellena el punto de extensión de T-09: lee la clave del avatar antes de anonimizar y la encola).
  - Dependencias: T-09, T-12, T-13.
  - Hecho cuando: cumplen los CA de RF-08 y RF-09 (200/400/413, `DELETE` → 200 `UserResponse`, clave `avatars/{userId:N}/{avatarId:N}`, 404 a extraños, anterior encolada, `UserUpdated`) y el borrado de cuenta encola la clave del avatar vigente.
- [x] **T-15** Pruebas del avatar.
  - Requisitos: RF-07, RF-08, RF-09.
  - Archivos: `api/tests/Nexora.Api.Tests/AvatarTests.cs` (nuevo).
  - Dependencias: T-14.
  - Hecho cuando: cubren los tipos válidos, 400 y 413, URL para dueño y compañeros y 404 para extraños, borrado de la clave anterior por la cola, `UserUpdated`, `DELETE` con 200 y, **al borrar la cuenta de un usuario con avatar, que su clave queda en `ObjectDeletions`** (caso movido desde T-10, donde el avatar aún no existe); `dotnet test` verde.
- [x] **T-16** Revisión del supervisor del incremento 2.
  - Requisitos: RF-08, RF-09.
  - Archivos: ninguno (revisión).
  - Dependencias: T-12 a T-15.
  - Hecho cuando: informe del supervisor.

## 3. Configuración de usuario en la web

- [x] **T-17** Capa de API de la web.
  - Requisitos: RF-08, RF-11, RF-13.
  - Archivos: `src/api/http.ts` (cuerpo `Blob`), `src/api/errors.ts` (`ApiError.extensions`), `src/api/types.ts` (`avatarId`), `src/api/client.ts` (`accountApi`), `src/api/http.test.ts`.
  - Dependencias: T-14.
  - Hecho cuando: una prueba verifica que un `Blob` se envía sin envolver y con su `Content-Type`, que `extensions` conserva `servers` y que `changePassword` llama a `setAccessToken` con el token nuevo (como `startSession`, `client.ts:8-11`); `npm test` verde.
- [x] **T-18** `AuthContext`: `updateUser`, `logoutAll` y `deleteAccount`.
  - Requisitos: RF-11, RF-13.
  - Archivos: `src/auth/AuthContext.tsx`, `src/auth/AuthContext.test.tsx`.
  - Dependencias: T-17.
  - Hecho cuando: las pruebas cubren que `logoutAll` y `deleteAccount` limpian la sesión local, que `updateUser` fusiona parcialmente (`displayName`, `avatarId`) y conserva el correo; el botón «Salir» de la prueba sigue funcionando.
- [x] **T-19** Realtime: evento `UserUpdated` y 401 al conectar.
  - Requisitos: RF-15.
  - Archivos: `src/realtime/events.ts`, `src/realtime/client.ts`, `src/realtime/client.test.ts`.
  - Dependencias: T-17.
  - Hecho cuando: una prueba demuestra que un 401 al negociar fuerza `refreshSession()` una sola vez y, si falla, cierra la sesión sin bucle.
- [x] **T-20** Rutas, menú y enlace del rail.
  - Requisitos: RF-10, RNF-04, RNF-05.
  - Archivos: `src/App.tsx`, `src/pages/UserSettingsPage.tsx` (nuevo), `src/pages/AppLayout.tsx` (rail `NavLink` y escucha de `UserUpdated`), `src/pages/AppLayout.test.tsx` (nuevo), `src/styles.css`.
  - Dependencias: T-18, T-19.
  - Hecho cuando: el avatar abre `/settings/account`, el menú tiene `nav` «Secciones de configuración» con `aria-current`, Escritorio solo aparece con `isDesktop()`, una prueba de `AppLayout` verifica el enlace del rail (`/settings`, `aria-label="Configuración de usuario"`) y que un `UserUpdated` propio llama a `updateUser`, y `sesion.spec.ts`, `flujos.spec.ts` y `capturas.spec.ts` siguen sin cambios.
- [x] **T-21** Sección Mi cuenta y `avatarImage.ts`.
  - Requisitos: RF-11.
  - Archivos: `src/account/AccountSection.tsx`, `src/account/avatarImage.ts`, `src/account/avatarImage.test.ts` (nuevos).
  - Dependencias: T-20.
  - Hecho cuando: cumple los CA de RF-11 (recorte a 256 px, rechazo de > 10 MB antes de decodificar, errores por campo, la contraseña errónea no cierra la sesión y el cambio correcto deja la sesión activa). `avatarImage.ts` decodifica con `createImageBitmap(file)` y `canvas`, nunca con `<img src=blob:>` ni `data:` (CSP, `infra/Caddyfile:70,75`), y la vista previa se pinta en el `canvas`.
- [x] **T-22** Secciones Voz y audio, Notificaciones y Escritorio; quitar `DesktopSection` de los ajustes de servidor.
  - Requisitos: RF-10, RF-12.
  - Archivos: `src/account/VoiceSection.tsx`, `src/account/NotificationsSection.tsx` (nuevos), `src/pages/SettingsPage.tsx` (líneas 10 y 372), `src/App.tsx` (subruta `desktop`).
  - Dependencias: T-20.
  - Hecho cuando: cumple los CA de RF-12 y los ajustes de servidor ya no contienen `desktop-settings`; el botón de `ServerView.tsx:246-250` sigue.
- [x] **T-23** Secciones Sesiones y Zona de peligro.
  - Requisitos: RF-13.
  - Archivos: `src/account/SessionsSection.tsx`, `src/account/DangerZoneSection.tsx` (nuevos), `src/styles.css`.
  - Dependencias: T-20, T-18.
  - Hecho cuando: cumple los CA de RF-13 (Owner bloquea con enlaces, `ELIMINAR` exacto, 409 recarga y muestra la lista).
- [x] **T-24** Pruebas Vitest de la página.
  - Requisitos: RF-10 a RF-13, RNF-05.
  - Archivos: `src/pages/UserSettingsPage.test.tsx` (nuevo).
  - Dependencias: T-21 a T-23.
  - Hecho cuando: cubren el menú y su condición de escritorio, **Mi cuenta**, **Voz y audio** (dispositivos y cambio con llamada activa), **Notificaciones** (permiso `default`, `granted` y `denied`), el botón de borrar desactivado con servidor propio y habilitado con `ELIMINAR`, y `ConfirmDialog` de cerrar sesiones; `npm run build`, `lint` y `test` verdes.
- [x] **T-25** Revisión del supervisor del incremento 3.
  - Requisitos: RF-10 a RF-13, RF-15, RNF-04, RNF-05.
  - Archivos: ninguno (revisión).
  - Dependencias: T-17 a T-24.
  - Hecho cuando: informe del supervisor.

Desviaciones aceptadas del incremento 3:

- La vista previa del avatar elegido se confirma con «Guardar avatar» o se cancela con «Descartar» (no se sube al elegir el archivo).
- El formulario de correo etiqueta la contraseña como «Confirma con tu contraseña».
- Voz y audio añade el botón «Permitir acceso al micrófono».
- El 401 de SignalR se detecta con `UnauthorizedTracker` (un `HttpClient` propio) en `src/realtime/hub.ts`, con pruebas de integración en `hub.integration.test.ts`.

## 4. Avatar en todos los sitios

- [x] **T-26** `Avatar`, `avatarCache` y CSS.
  - Requisitos: RF-14.
  - Archivos: `src/components/Avatar.tsx`, `src/profile/avatarCache.ts` (nuevos), `src/styles.css` (`.avatar-img`), `src/components/Avatar.test.tsx`, `src/profile/avatarCache.test.ts` (nuevos).
  - Dependencias: T-17.
  - Hecho cuando: las pruebas cubren imagen e inicial, fallo de carga, deduplicación de peticiones, renovación con < 60 s y descarte de URL con esquema no `http(s)`.
- [x] **T-27** Sustituir la inicial en rail, perfil, pila de avatares y cajón.
  - Requisitos: RF-14.
  - Archivos: `src/pages/AppLayout.tsx` (línea 116), `src/pages/ServerView.tsx` (líneas 98-112 y 284), `src/pages/MembersDrawer.tsx` (línea 18), `src/pages/MembersDrawer.test.tsx`.
  - Dependencias: T-26.
  - Hecho cuando: los cuatro sitios usan `Avatar`, la presencia sigue como `children` y `chat.spec.ts` y `moderacion.spec.ts` siguen verdes.
- [x] **T-28** Avatar en mensajes y voz.
  - Requisitos: RF-14.
  - Archivos: `src/chat/MessageItem.tsx` (línea 90), `src/voice/VoiceParticipants.tsx` (línea 85, prop `profileOf(userId)` que devuelve `{displayName, avatarId}`; se usa también en el texto del nombre y en los `aria-label`), `src/pages/ServerView.tsx` (construye `profileOf` desde los miembros), pruebas afectadas.
  - Dependencias: T-27.
  - Hecho cuando: los ex-miembros conservan la inicial; una prueba de `VoiceParticipants` demuestra que, tras un renombrado, el texto y los `aria-label` usan el nombre de los miembros y no el del estado de voz en Redis; `voz.spec.ts` sigue verde (cuenta 0 de `img` en la fila del participante, ya que el avatar es `aria-hidden`).
- [x] **T-29** `UserUpdated` en miembros y mensajes.
  - Requisitos: RF-15.
  - Archivos: `src/pages/ServerView.tsx` (`members.setData`), `src/pages/ServerView.test.tsx` (nuevo, o prueba de miembros), `src/chat/ChatChannel.tsx`, `src/chat/messages.ts` (`renameAuthor` en `listReducer`), `src/chat/messages.test.ts`.
  - Dependencias: T-19, T-28.
  - Hecho cuando: una prueba de `renameAuthor` actualiza el nombre de autor en todos los mensajes del usuario, una prueba de `ServerView`/miembros verifica que un `UserUpdated` actualiza la fila de `members`, y `npm test` verde.
- [x] **T-30** Revisión del supervisor del incremento 4.
  - Requisitos: RF-14, RF-15.
  - Archivos: ninguno (revisión).
  - Dependencias: T-26 a T-29.
  - Hecho cuando: informe del supervisor.

## 5. e2e y documentación

- [x] **T-31** e2e del perfil.
  - Requisitos: RF-02, RF-05, RF-06, RF-07, RF-08, RF-14, RF-15.
  - Archivos: `web/e2e/perfil.spec.ts` (nuevo).
  - Dependencias: T-30.
  - Hecho cuando: cubre renombrar (el otro cliente lo ve sin recargar), subir avatar (rail y otro cliente), cambiar la contraseña y volver a entrar, cerrar todas las sesiones (la segunda página acaba en `/login`) y el borrado (Owner bloqueado; tras borrar el servidor, la cuenta se borra, el login falla y el otro ve «Usuario eliminado»). Si la prueba vuelve a registrar el correo, crea antes una invitación (el registro la exige salvo al primer usuario).
- [x] **T-32** Documentación.
  - Requisitos: RNF-03, RNF-06.
  - Archivos: `README.md` (endpoints, evento, límites del avatar, política `account`, claim `sst`), `AGENTS.md` (línea de estado), `desktop/README.md` (Configuración de usuario → Escritorio).
  - Dependencias: T-30.
  - Hecho cuando: los textos coinciden con la implementación y no contienen credenciales ni datos reales.
- [x] **T-33** Verificación global.
  - Requisitos: RNF-04, RNF-06.
  - Archivos: ninguno.
  - Dependencias: T-31, T-32.
  - Hecho cuando: pasan `dotnet build` y `dotnet test api/Nexora.slnx`, `npm run build`, `npm run lint`, `npm test`, `npm run test:e2e` (incluidas `sesion`, `flujos` y `capturas`) y `node .githooks/scan-leaks.mjs --all`; `git diff` de `package.json`, `package-lock.json` y `.csproj` vacío.
- [x] **T-34** Revisión final del supervisor.
  - Requisitos: todos.
  - Archivos: ninguno (revisión). Propuesta de mensajes de commit en Conventional Commits, sin atribución a IA.
  - Dependencias: T-33.
  - Hecho cuando: informe del supervisor; dos rechazos seguidos implican consultar al usuario.

## Trazabilidad requisito a tareas

| Requisito | Tareas |
|---|---|
| RF-01 Modelo, migración y DTO | T-01, T-06 (prueba de `avatarId` y de campos ausentes) |
| RF-02 Editar el nombre visible | T-07, T-10, T-31 |
| RF-03 Evento `UserUpdated` | T-05, T-10 (incluye el usuario sin servidores) |
| RF-04 Cambiar el correo | T-07, T-10 (bloqueo tras 5 fallos) |
| RF-05 Cambiar la contraseña | T-02, T-07, T-08, T-10, T-17, T-18, T-21, T-31 |
| RF-06 Cerrar todas las sesiones | T-02, T-08, T-10, T-31 |
| RF-07 Borrar la cuenta | T-02, T-07, T-09, T-10, T-14, T-15, T-31 |
| RF-08 Subir y quitar el avatar | T-12, T-13, T-14, T-15, T-17, T-31 |
| RF-09 Leer el avatar | T-12, T-14, T-15 |
| RF-10 Página «Configuración de usuario» | T-20, T-22, T-24 |
| RF-11 Mi cuenta | T-17, T-18, T-21, T-24 |
| RF-12 Voz y audio, Escritorio y Notificaciones | T-22, T-24 |
| RF-13 Sesiones y Zona de peligro | T-17, T-18, T-23, T-24 |
| RF-14 Avatar en la interfaz | T-26, T-27, T-28, T-31 |
| RF-15 `UserUpdated` en el cliente | T-19, T-20, T-29, T-31 |
| RNF-01 Invalidación de sesiones y SignalR | T-02, T-03, T-05, T-08, T-09, T-10 |
| RNF-02 Privacidad y logs | T-07, T-09, T-10 (logs con `CaptureLoggerProvider`) |
| RNF-03 Límites de uso | T-04, T-10 (11.ª → 429), T-14, T-32 |
| RNF-04 Contrato de pruebas e2e | T-20, T-33 |
| RNF-05 Accesibilidad | T-20, T-24, T-25 |
| RNF-06 Restricciones | T-32, T-33 |
