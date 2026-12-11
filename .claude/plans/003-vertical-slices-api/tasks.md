# Vertical slices en la API: tareas

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [plan.md](plan.md)

Estado: plan redactado y pendiente de aprobación; ninguna tarea empezada. Rutas relativas a `api/src/Nexora.Api/`; las de pruebas, a `api/tests/Nexora.Api.Tests/`. Verificación común de cada incremento (con Docker en marcha): `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx` en verde, sin modificar ninguna prueba existente (RNF-08). Los mensajes de commit siguen Conventional Commits, no llevan atribución a IA y los ejecuta el usuario.

Nota (plan 004, [`004-tunit-pruebas-api`](../004-tunit-pruebas-api/tasks.md)): el plan 004 migra las pruebas de xUnit a TUnit y se ejecuta **entre el incremento 1 y el incremento 2** de este plan. Desde el incremento 2, las pruebas citadas aquí (`EndpointMapTests`, `ValidationContractTests`, `ValidationBehaviorTests` y `ArchitectureTests`) son TUnit, con `[Test]`, `[Arguments]`, `await Assert.That(...)`, `[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]` si usan la API y `[NotInParallel(nameof(<Clase>))]`. Ninguna tarea de este plan nombra APIs de xUnit. Ajustes necesarios al retomarlo, sin reescribirlo ahora:
- RNF-08 (specs.md), la «Verificación» de plan.md (`git diff --stat api/tests` solo con archivos nuevos) y T-31 comparan las pruebas con el estado previo. La referencia pasa a ser el commit que cierra el plan 004, no `9d5cc03`, porque 004 reescribe todos los archivos de prueba.
- `intent.md`, en su decisión 7, habla de «241 métodos `[Fact]`/`[Theory]`». Tras 004 son los mismos métodos con `[Test]`.
- plan.md (Riesgos) propone `dotnet test --filter`. Con Microsoft.Testing.Platform se usa `--treenode-filter "/*/*/<Clase>/*"`.
- `dotnet test api/Nexora.slnx` no cambia, pero necesita el `global.json` de la raíz que añade el plan 004.
- `specs.md:5` define «igual que hoy» como el código de `api/src` en `9d5cc03`. Eso no cambia: el plan 004 no toca `api/src`. Solo cambia la referencia de las pruebas (primer punto).
- **Cobertura mínima (RF-09 del plan 004):** desde el incremento 2, cada slice migrado (handler, validador y endpoint) debe cumplir las seis categorías de la regla, y el `supervisor` lo comprueba en cada revisión (T-10, T-15, T-20, T-25, T-28 y T-32). Ajuste al retomar este plan: las tareas de slices piden hoy solo que las pruebas existentes y las de contrato sigan en verde. Si a un slice le falta una categoría (por ejemplo, la 6: que no se publique el evento de SignalR si falla la validación), se añade la prueba que falte, como prueba nueva, sin modificar las existentes (RNF-08). La categoría 6 se cubre sin librerías de mocks, también en `ValidationBehaviorTests` (T-09).

## 1. Red de contrato (sin código de producción)

- [x] **T-01** Inventario de endpoints.
  - Requisitos: RF-11, RNF-01.
  - Archivos: `EndpointMapTests.cs` (nuevo).
  - Dependencias: ninguna.
  - Hecho cuando: la prueba compara una lista literal con método, patrón, autorización o `AllowAnonymous` y política de límite de las 49 rutas de RF-05, más `/health`, `/api/livekit/webhook` y `/hubs/chat` (y su `negotiate`). Pasa con el código actual.
- [x] **T-02** Contrato de validación y orden de comprobaciones.
  - Requisitos: RF-03 a RF-07, RF-11, RNF-01.
  - Archivos: `ValidationContractTests.cs` (nuevo).
  - Dependencias: ninguna.
  - Hecho cuando:
    - hay un caso con el cuerpo `errors` exacto (claves, mensajes, orden, `status`, `title` y `type`) por cada fila de RF-06 y RF-07;
    - cada endpoint H de RF-05 tiene «no miembro + cuerpo inválido → 404» y, si exige Admin u Owner, «Member + cuerpo inválido → 403»;
    - están los casos de `PATCH` de canal inexistente con `e2ee` → 404 y de mensaje en canal de voz → 400 `BadRequest`;
    - todo pasa con el código actual.
- [x] **T-03** Revisión del `supervisor` del incremento 1. Nota: `APROBADO` en la segunda ronda, con 435/435 casos superados y las mutaciones detectadas.
  - Requisitos: RF-05, RF-06, RF-07, RF-11.
  - Archivos: ninguno (revisión).
  - Dependencias: T-01, T-02.
  - Hecho cuando: el informe es `APROBADO` y confirma la cobertura de todas las filas P, H y E y que las pruebas pasan con el código actual.

## 2. Infraestructura y piloto (Canales y crear servidor)

- [ ] **T-04** Paquetes.
  - Requisitos: RF-02, RNF-02.
  - Archivos: `Nexora.Api.csproj`.
  - Dependencias: T-03.
  - Hecho cuando: el csproj añade `MediatR` 12.5.x, `FluentValidation` 12.x y `FluentValidation.DependencyInjectionExtensions` 12.x con versión fija y licencia Apache-2.0 comprobada en nuget.org, y `dotnet build` pasa sin advertencias. Si aparece un aviso de auditoría de NuGet, se consulta al usuario.
- [ ] **T-05** Piezas comunes y registro.
  - Requisitos: RF-02, RF-03, RF-04, RNF-05.
  - Archivos: `Common/RequestValidation.cs`, `Common/ValidationBehavior.cs` y `Common/ValidationRules.cs` (nuevos); `Common/ApiResults.cs` (`Validation`); `Program.cs` (`AddMediatR`, `AddValidatorsFromAssemblyContaining<Program>(includeInternalTypes: true)` y `AddScoped<RequestValidation>()`).
  - Dependencias: T-04.
  - Hecho cuando: compila; `ValidationBehavior<TRequest, TResponse>` lleva `where TRequest : notnull` (lo exige `IPipelineBehavior`; sin ella, CS8714 con `Nullable` y `TreatWarningsAsErrors`) y `TResponse` no lleva restricción; `ValidName` reproduce `ValidationErrors.Name`; el behavior ignora los comandos `IValidateAfterAccess`; nada registra logs ni expone `AttemptedValue`.
- [ ] **T-06** Sobrecargas de acceso por `Guid userId`.
  - Requisitos: RF-09.
  - Archivos: `Servers/ServerAccess.cs`, `Messages/MessageSupport.cs`.
  - Dependencias: T-05.
  - Hecho cuando: las sobrecargas de `ClaimsPrincipal` delegan en las nuevas (una sola implementación) y las pruebas siguen en verde.
- [ ] **T-07** Canales en slices.
  - Requisitos: RF-01, RF-04, RF-05, RF-06, RF-07, RF-08, RF-09, RNF-03.
  - Archivos: `Channels/ChannelSupport.cs`, `ListChannels.cs`, `CreateChannel.cs`, `UpdateChannel.cs` y `DeleteChannel.cs` (nuevos); `Channels/ChannelEndpoints.cs` (compositor).
  - Dependencias: T-06.
  - Hecho cuando: `CreateChannel` y `UpdateChannel` son H; el `e2ee` de `UpdateChannel` va con `ApiResults.Validation` después del 404; transacciones, outbox y eventos idénticos; `EndpointMapTests` y `ValidationContractTests` en verde.
- [ ] **T-08** `CreateServer` en slice y `ServerSupport`.
  - Requisitos: RF-01, RF-03, RF-06, RF-09.
  - Archivos: `Servers/CreateServer.cs` y `Servers/ServerSupport.cs` (nuevos); `Servers/ServerEndpoints.cs`; `Invites/InviteEndpoints.cs:164` (usa `ServerSupport.ToResponse`).
  - Dependencias: T-05.
  - Hecho cuando: `POST /api/servers` valida por el pipeline (P) con el cuerpo exacto, y los otros cuatro endpoints de servidores siguen funcionando sin cambios.
- [ ] **T-09** Pruebas del behavior y de arquitectura.
  - Requisitos: RF-02, RF-03, RF-08, RF-11, RNF-01, RNF-04.
  - Archivos: `ValidationBehaviorTests.cs` y `ArchitectureTests.cs` (nuevos).
  - Dependencias: T-05.
  - Hecho cuando:
    - las pruebas unitarias cubren: sin validador, sin fallos, varias claves en orden, dos fallos en una clave (solo el primero), marcador ignorado y sin `AttemptedValue`;
    - las de arquitectura comprueban que cada `AbstractValidator<T>` se resuelve, que cada `IBaseRequest` es `IRequest<IResult>` con un handler, que todo comando con `IValidateAfterAccess` tiene un `IValidator<T>` registrado y que ningún `IAcceptsMetadata.RequestType` es un `IBaseRequest`.
- [ ] **T-10** Revisión del `supervisor` del incremento 2.
  - Requisitos: RF-01 a RF-09, RNF-01 a RNF-06.
  - Archivos: ninguno (revisión).
  - Dependencias: T-04 a T-09.
  - Hecho cuando: el informe es `APROBADO`, con la comparación línea a línea de los handlers frente a `ChannelEndpoints.cs` y `ServerEndpoints.Create` originales.

## 3. Servidores, miembros e invitaciones

- [ ] **T-11** `MembershipSupport` e `InviteSupport`.
  - Requisitos: RF-09.
  - Archivos: `Servers/MembershipSupport.cs` e `Invites/InviteSupport.cs` (nuevos); llamadas en `Account/AccountEndpoints.cs:191,260`, `Moderation/ModerationEndpoints.cs:88`, `Servers/ServerEndpoints.cs:99` y `Auth/AuthEndpoints.cs:69,91`.
  - Dependencias: T-10.
  - Hecho cuando: ningún archivo llama a `MemberEndpoints.*` ni a `InviteEndpoints.*` fuera de su `Map`; pruebas en verde.
- [ ] **T-12** Servidores: `ListServers`, `GetServer`, `RenameServer` (H) y `DeleteServer`.
  - Requisitos: RF-01, RF-04, RF-05, RF-06, RNF-03.
  - Archivos: `Servers/ListServers.cs`, `GetServer.cs`, `RenameServer.cs` y `DeleteServer.cs` (nuevos); `Servers/ServerEndpoints.cs` (compositor).
  - Dependencias: T-11.
  - Hecho cuando: la transacción de `DeleteServer` (revocaciones, outbox de voz, `ObjectDeletionQueue` y `ExecuteDeleteAsync`), `ServerDeletedAsync` y `TryNowAsync` son idénticos; pruebas en verde.
- [ ] **T-13** Miembros: `ListMembers`, `LeaveServer`, `ChangeMemberRole` (H) y `KickMember`.
  - Requisitos: RF-01, RF-04, RF-05, RF-06, RNF-03.
  - Archivos: `Servers/ListMembers.cs`, `LeaveServer.cs`, `ChangeMemberRole.cs` y `KickMember.cs` (nuevos); `Servers/MemberEndpoints.cs` (compositor).
  - Dependencias: T-11.
  - Hecho cuando: el orden de RF-05 (filas 19 a 22) se cumple; `KickMember` mantiene `StageExpulsion` y `ModerationSupport.Log` en un único `SaveChanges`; pruebas en verde.
- [ ] **T-14** Invitaciones: `CreateInvite` (H), `ListInvites`, `RevokeInvite` y `AcceptInvite`.
  - Requisitos: RF-01, RF-04, RF-05, RF-06, RNF-03.
  - Archivos: `Invites/CreateInvite.cs`, `ListInvites.cs`, `RevokeInvite.cs` y `AcceptInvite.cs` (nuevos); `Invites/InviteEndpoints.cs` (compositor; `accept` sobre `app` con `RequireAuthorization`).
  - Dependencias: T-11.
  - Hecho cuando: el validador de `CreateInvite` recibe `TimeProvider`; `AcceptInvite` conserva el `ExecuteUpdateAsync` condicional, el `catch` de `UniqueViolation` y la respuesta «ya miembro»; `InviteTests` en verde.
- [ ] **T-15** Revisión del `supervisor` del incremento 3.
  - Requisitos: RF-01 a RF-09, RNF-01, RNF-03, RNF-06.
  - Archivos: ninguno (revisión).
  - Dependencias: T-11 a T-14.
  - Hecho cuando: el informe es `APROBADO`.

## 4. Mensajes, lectura y adjuntos

- [ ] **T-16** `MessageSupport.ContentError` y límites de página.
  - Requisitos: RF-06, RF-07, RF-09.
  - Archivos: `Messages/MessageSupport.cs`, `Moderation/ModerationEndpoints.cs:247-251`.
  - Dependencias: T-15.
  - Hecho cuando: `ContentError` es puro, con la misma precedencia de mensajes que `ValidateContent` (que se elimina); `DefaultPageLimit` y `MaxPageLimit` sustituyen a `MessageEndpoints.DefaultLimit` y `MaxLimit`; `NextId`, `MinIdAt` y `Compare` siguen públicos.
- [ ] **T-17** Mensajes: `ListMessages` (H), `CreateMessage` (H y E), `EditMessage` (E) y `DeleteMessage`.
  - Requisitos: RF-01, RF-04, RF-05, RF-06, RF-07, RNF-03.
  - Archivos: `Messages/ListMessages.cs`, `CreateMessage.cs`, `EditMessage.cs` y `DeleteMessage.cs` (nuevos); `Messages/MessageEndpoints.cs` (compositor, con `messages` y `message-edits` en cada slice).
  - Dependencias: T-16.
  - Hecho cuando: los `ExecuteUpdateAsync` condicionales, el `ExecuteSqlAsync` de menciones y de borrado, `ModerationSupport.Log` y el orden commit → `PublishAsync` son idénticos; `MessageTests` en verde.
- [ ] **T-18** Lectura: `MarkChannelRead` (H) y `GetUnread`.
  - Requisitos: RF-01, RF-04, RF-05, RF-06.
  - Archivos: `Messages/MarkChannelRead.cs` y `GetUnread.cs` (nuevos); `Messages/ReadStateEndpoints.cs` (compositor sobre `app`).
  - Dependencias: T-16.
  - Hecho cuando: el SQL de `ChannelReadStates` y el de no leídos son idénticos; `UnreadResponse` sigue siendo de primer nivel; `UnreadTests` en verde.
- [ ] **T-19** Adjuntos: `CreateAttachment` (H) y `GetAttachmentDownload`.
  - Requisitos: RF-01, RF-04, RF-05, RF-06.
  - Archivos: `Attachments/CreateAttachment.cs` y `GetAttachmentDownload.cs` (nuevos); `Attachments/AttachmentEndpoints.cs` (compositor, `uploads` en `CreateAttachment`).
  - Dependencias: T-16.
  - Hecho cuando: el validador recibe `IOptions<AttachmentOptions>`; el handler normaliza `contentType` y `FileNames.Sanitize` igual que hoy; `AttachmentTests` en verde.
- [ ] **T-20** Revisión del `supervisor` del incremento 4.
  - Requisitos: RF-01 a RF-09, RNF-01, RNF-03, RNF-06.
  - Archivos: ninguno (revisión).
  - Dependencias: T-16 a T-19.
  - Hecho cuando: el informe es `APROBADO`.

## 5. Auth, cuenta y avatar

- [ ] **T-21** `AuthSession`.
  - Requisitos: RF-08, RF-09.
  - Archivos: `Auth/AuthSession.cs` (nuevo); llamadas en `Account/AccountEndpoints.cs` y `Account/AvatarEndpoints.cs`.
  - Dependencias: T-20.
  - Hecho cuando: las cookies llevan los mismos atributos (`HttpOnly`, `SameSite=Strict`, `Secure` por opción, `Path=/api/auth` y `Expires`); pruebas en verde.
- [ ] **T-22** Auth: `Register` (P y E), `Login` (P), `RefreshSession`, `Logout` y `GetMe`.
  - Requisitos: RF-01, RF-03, RF-05, RF-06, RF-07, RF-08, RNF-03, RNF-05.
  - Archivos: `Auth/Register.cs`, `Login.cs`, `RefreshSession.cs`, `Logout.cs` y `GetMe.cs` (nuevos); `Auth/AuthEndpoints.cs` (compositor); `Program.cs` (`AddHttpContextAccessor()`).
  - Dependencias: T-21.
  - Hecho cuando: el grupo `/api/auth` sigue siendo anónimo con `auth`; `GetMe` va sobre `app` sin límite; `pg_advisory_xact_lock`, `DummyHash` y `ILogger<TokenService>` están intactos; `AuthTests` y `JwtValidationTests` en verde.
- [ ] **T-23** Cuenta: `UpdateProfile` (P), `ChangeEmail` (P y E), `ChangePassword` (P y E), `LogoutAll` y `DeleteAccount` (P y E).
  - Requisitos: RF-01, RF-03, RF-05, RF-06, RF-07, RF-08, RNF-03, RNF-05.
  - Archivos: `Account/AccountSupport.cs`, `UpdateProfile.cs`, `ChangeEmail.cs`, `ChangePassword.cs`, `LogoutAll.cs` y `DeleteAccount.cs` (nuevos); `Account/AccountEndpoints.cs` (compositor).
  - Dependencias: T-21.
  - Hecho cuando:
    - la verificación con `CurrentPassword.VerifyAsync` va después de la validación de forma, como hoy;
    - el `SELECT … FOR UPDATE`, la anonimización, `RemoveLateMembershipsAsync` y la categoría literal `"Nexora.Api.Account.AccountEndpoints"` están intactos;
    - `AccountTests` (incluidos el bloqueo tras 5 fallos y los logs sin PII) en verde.
- [ ] **T-24** Avatar: `UploadAvatar`, `RemoveAvatar` y `GetAvatar`.
  - Requisitos: RF-01, RF-05, RF-08, RNF-03, RNF-05.
  - Archivos: `Account/AvatarSupport.cs`, `UploadAvatar.cs`, `RemoveAvatar.cs` y `GetAvatar.cs` (nuevos); `Account/AvatarEndpoints.cs` (compositor; `GetAvatar` sobre `app` sin límite).
  - Dependencias: T-21.
  - Hecho cuando: el comando lleva `Stream Body`, `ContentLength` y `ContentType`; el orden 413 → 400 → 401 → 200 se mantiene; el borrado del objeto huérfano y la categoría literal `"Nexora.Api.Account.AvatarEndpoints"` están intactos; `AvatarTests` en verde.
- [ ] **T-25** Revisión del `supervisor` del incremento 5.
  - Requisitos: RF-01 a RF-09, RNF-01, RNF-03 a RNF-06.
  - Archivos: ninguno (revisión).
  - Dependencias: T-21 a T-24.
  - Hecho cuando: el informe es `APROBADO`.

## 6. Voz (HTTP) y moderación

- [ ] **T-26** Voz: `IssueVoiceToken`, `ListVoiceStates` y `SetSelfVoiceState` (H).
  - Requisitos: RF-01, RF-04, RF-05, RF-06, RNF-05, RNF-07.
  - Archivos: `Voice/IssueVoiceToken.cs`, `ListVoiceStates.cs` y `SetSelfVoiceState.cs` (nuevos); `Voice/VoiceEndpoints.cs` (compositor, con `voice` y `voice-state`).
  - Dependencias: T-25.
  - Hecho cuando: los permisos del token (`CanPublishSources`), el `try/catch` de Redis, el outbox de voz y `ILogger<VoiceState>` son idénticos; `VoiceWebhook.cs` sin cambios; `VoiceTokenTests` y `VoiceStateTests` en verde.
- [ ] **T-27** Moderación: `ModerationSupport` y 8 slices.
  - Requisitos: RF-01, RF-04, RF-05, RF-06, RF-09, RNF-03.
  - Archivos: `Moderation/ModerationSupport.cs`, `ListBans.cs`, `BanUser.cs`, `UnbanUser.cs`, `VoiceMuteUser.cs`, `VoiceUnmuteUser.cs`, `DisconnectFromVoice.cs`, `StopScreenShare.cs` y `GetModerationLog.cs` (nuevos); `Moderation/ModerationEndpoints.cs` (compositor).
  - Dependencias: T-25.
  - Hecho cuando: `RequireVoiceTargetAsync` recibe `Guid userId` y lo usan los cuatro slices de voz; los `catch (DbUpdateException)` y el registro de moderación son idénticos; `ModerationTests` en verde.
- [ ] **T-28** Revisión del `supervisor` del incremento 6.
  - Requisitos: RF-01 a RF-09, RNF-01, RNF-03, RNF-06, RNF-07.
  - Archivos: ninguno (revisión).
  - Dependencias: T-26, T-27.
  - Hecho cuando: el informe es `APROBADO`.

## 7. Limpieza y documentación

- [ ] **T-29** Retirar lo que queda sin uso.
  - Requisitos: RF-10.
  - Archivos: `Common/ApiResults.cs`, `Servers/ServerAccess.cs`, `Messages/MessageSupport.cs` y los `XxxEndpoints.cs`.
  - Dependencias: T-28.
  - Hecho cuando: `grep -rn "ValidationErrors" api/src` no devuelve nada; las sobrecargas de `ClaimsPrincipal` y los métodos privados huérfanos están eliminados; los `XxxEndpoints.cs` solo contienen grupos y llamadas a `Map`; build sin advertencias.
- [ ] **T-30** Documentación.
  - Requisitos: RNF-09.
  - Archivos: `AGENTS.md`.
  - Dependencias: T-29.
  - Hecho cuando: la fila `api/` de «Arquitectura prevista», el «Estado» y «Convenciones» describen los slices, MediatR 12.5 (con la nota de no subir a la 13 por licencia), FluentValidation, `IValidateAfterAccess` y el compositor por área. El README no cambia.
- [ ] **T-31** Verificación final.
  - Requisitos: RNF-01, RNF-02, RNF-05, RNF-07, RNF-08.
  - Archivos: ninguno.
  - Dependencias: T-29, T-30.
  - Hecho cuando: `dotnet build` y `dotnet test` en verde; `git diff --stat` sin cambios en pruebas existentes, `Realtime/`, `Voice/VoiceWebhook.cs`, `web/`, `desktop/` ni `infra/`; `node .githooks/scan-leaks.mjs --all` limpio.
- [ ] **T-32** Revisión final del `supervisor`.
  - Requisitos: todos.
  - Archivos: ninguno (revisión).
  - Dependencias: T-31.
  - Hecho cuando: el informe es `APROBADO`.

## Trazabilidad requisito a tareas

| Requisito | Tareas |
|---|---|
| RF-01 Estructura de slices | T-07, T-08, T-12, T-13, T-14, T-17, T-18, T-19, T-22, T-23, T-24, T-26, T-27, T-29 |
| RF-02 Registro | T-04, T-05, T-09 |
| RF-03 `ValidationBehavior` y formato | T-02, T-05, T-08, T-09, T-22, T-23 |
| RF-04 Validación tras el acceso | T-02, T-05, T-07, T-12, T-13, T-14, T-17, T-18, T-19, T-26, T-27 |
| RF-05 Orden por endpoint | T-01, T-02, T-07, T-12, T-13, T-14, T-17, T-18, T-19, T-22, T-23, T-24, T-26, T-27 |
| RF-06 Reglas equivalentes | T-02, T-05, T-07, T-08, T-12, T-13, T-14, T-16, T-17, T-18, T-19, T-22, T-23, T-26, T-27 |
| RF-07 Errores dependientes del estado | T-02, T-05, T-07, T-16, T-17, T-22, T-23 |
| RF-08 Datos de entrada del comando | T-07, T-09, T-21, T-22, T-23, T-24 |
| RF-09 Utilidades compartidas | T-06, T-07, T-08, T-11, T-16, T-21, T-27 |
| RF-10 Retirada | T-29 |
| RF-11 Pruebas nuevas | T-01, T-02, T-09 |
| RNF-01 Contrato idéntico | T-01, T-02, T-09, T-31 |
| RNF-02 Dependencias y licencias | T-04, T-31 |
| RNF-03 Transacciones y eventos | T-07, T-12, T-13, T-14, T-17, T-22, T-23, T-24, T-27 |
| RNF-04 Seguridad | T-09 |
| RNF-05 Privacidad y logs | T-05, T-22, T-23, T-24, T-26, T-31 |
| RNF-06 Sin coste adicional | T-10, T-15, T-20, T-25, T-28 |
| RNF-07 Fuera de MediatR | T-26, T-31 |
| RNF-08 Pruebas existentes intactas | todas (verificación común), T-31 |
| RNF-09 Documentación | T-30 |
