# Vertical slices en la API: plan técnico

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [tasks.md](tasks.md)

Las rutas son relativas a `api/src/Nexora.Api/`, y las de pruebas, a `api/tests/Nexora.Api.Tests/`, salvo que se indique otra cosa.

## Hechos del código que condicionan el diseño

- .NET 10 (SDK 10.0.403), minimal APIs. `Nexora.Api.csproj:7` tiene `TreatWarningsAsErrors=true` y las versiones de los paquetes van en el propio csproj (`:11-24`); no hay `Directory.Packages.props`. Todo el registro de DI está en `Program.cs:27-258` y los `Map` de las áreas en `Program.cs:291-303` (más el hub en `:304` y `/health` en `:285-289`).
- `ValidationErrors.Add` **sobrescribe** el mensaje de una clave (`Common/ApiResults.cs:41`, `_errors[field] = [message]`): cada clave lleva siempre un único mensaje. En ningún endpoint se añaden dos errores a la misma clave en una misma pasada. `ToResult()` es `Results.ValidationProblem(_errors)` (`:54`), y las claves se emiten en orden de inserción.
- `ValidationErrors.Name` (`Common/ApiResults.cs:44-52`) recorta el valor, valida longitud y caracteres de control **sobre el valor recortado** y devuelve el valor recortado, que es el que se persiste.
- **El acceso va antes que la validación en 11 de los 19 endpoints que validan.** Por ejemplo:
  - `Channels/ChannelEndpoints.cs:45` (`RequireAsync`) va antes de `:48-56` (validación).
  - `Servers/ServerEndpoints.cs:73` va antes de `:76-78`.
  - `Messages/MessageEndpoints.cs:71` va antes de `:75-80`.
  - `Invites/InviteEndpoints.cs:53` va antes de `:57-62`.

  En cambio, `ServerEndpoints.Create` (`:32-34`), Auth y Cuenta validan primero (`Account/AccountEndpoints.cs:72`: «El correo se valida ANTES de tocar el contador de fallos»). Lista completa en RF-05 de [specs.md](specs.md). Un behavior que validara siempre antes del handler cambiaría 404/403 por 400 en esos 11 casos.
- Algunas validaciones dependen del estado:
  - `e2ee` necesita el tipo del canal leído de la base de datos (`ChannelEndpoints.cs:88-92`).
  - El contenido al editar necesita saber si el mensaje tiene adjuntos (`MessageEndpoints.cs:148-151`).
  - Los adjuntos al crear (`:87-99`).
  - La contraseña errónea (`AccountEndpoints.cs:44-49`) y la política de Identity (`AuthEndpoints.cs:81`, `AccountEndpoints.cs:118-122`).
- `CreateInvite` valida con el instante actual (`InviteEndpoints.cs:56-59`) y `CreateAttachment` con `AttachmentOptions.MaxSizeBytes` (`AttachmentEndpoints.cs:30-38`).
- **Las pruebas existentes no comprueban cuerpos de validación.** En `api/tests` no aparece `errors`, `ValidationProblemDetails` ni ninguno de los mensajes (`grep`); solo se comprueban códigos de estado (p. ej. `PermissionTests.cs:14-80`). Tampoco hay casos de «no miembro con cuerpo inválido». La web sí depende de las claves: `web/src/api/errors.ts:28-31` (`field()` toma `fieldErrors[name][0]`) y los formularios leen `name`, `type`, `e2ee`, `email`, `displayName`, `password`, `inviteCode`, `currentPassword`, `newPassword`, `confirmation`, `expiresAt`, `maxUses`, `content` y `attachmentIds`.
- Las pruebas usan directamente `MessageSupport.NextId`, `MinIdAt` y `Compare` (`MessageTests.cs:78`, `UnreadTests.cs:63-68,116`) y deserializan DTO de primer nivel (`ChannelResponse`, `MessageDto`, `MessagePage`, `MemberResponse`, `ServerResponse`, `UploadResponse`, `BanResponse`, `InviteResponse`, `UnreadResponse`, `ModerationLogPage` y `DownloadResponse`). Ninguna prueba referencia una clase `XxxEndpoints`, `ValidationErrors`, `ServerAccess` ni un record de petición.
- Utilidades compartidas entre áreas que viven en clases de endpoints:
  - `AuthEndpoints.StartSessionAsync`, `BuildResponse`, `ToResponse` y `DeleteRefreshCookie` (`Auth/AuthEndpoints.cs:160-193`), usadas por Cuenta y Avatar.
  - `InviteEndpoints.ConsumeAsync` y `AnnounceJoinAsync` (`Invites/InviteEndpoints.cs:35-47,150-158`), usadas por el registro.
  - `MemberEndpoints.Revocation` y `StageExpulsion` (`Servers/MemberEndpoints.cs:65-79`), usadas por el borrado de servidor, el veto y el borrado de cuenta.
  - `ServerEndpoints.ToResponse` (`:26`), usada por las invitaciones.
  - `MessageEndpoints.DefaultLimit` y `MaxLimit` (`Messages/MessageEndpoints.cs:19-20`), usadas por el registro de moderación (`Moderation/ModerationEndpoints.cs:247-251`).
- Hay dos grupos `/api/auth` con políticas distintas: el anónimo con límite `auth` (`AuthEndpoints.cs:32`) y el autenticado con límite `account` (`AccountEndpoints.cs:38`). `GET /api/me` (`AuthEndpoints.cs:38`) y `GET /api/users/{id}/avatar` (`AvatarEndpoints.cs:25`) se mapean sobre `app`, **sin** el límite `account` del grupo `/api/me`.
- **No hay `IFormFile` ni respuestas en streaming.**
  - El `PUT /api/me/avatar` lee `HttpRequest.Body` crudo con tope (`AvatarEndpoints.cs:33-45`) y usa `request.ContentType` (`:66`).
  - Los adjuntos suben directamente a S3 con una URL prefirmada (`AttachmentEndpoints.cs:58-62`).
- Categorías de log que deben conservarse:
  - `ILogger<TokenService>` (`AuthEndpoints.cs:99`) y `ILogger<VoiceState>` (`VoiceEndpoints.cs:30`).
  - Las literales `"Nexora.Api.Account.AccountEndpoints"` (`AccountEndpoints.cs:156`) y `"Nexora.Api.Account.AvatarEndpoints"` (`AvatarEndpoints.cs:58`).
- `ThrowOnBadRequest=false` (`Program.cs:257`) y `AddProblemDetails()` (`:258`). Los errores de enlace no pasan por los handlers y no cambian mientras se enlacen los mismos tipos.
- Versiones en nuget.org a fecha de este plan: MediatR 12.5.0 es la última 12.x (`licenseExpression` Apache-2.0; la 13.0.0 ya no la declara). FluentValidation y FluentValidation.DependencyInjectionExtensions van por la 12.2.0 (Apache-2.0).

## Diseño común

### Piezas en `Common/`

- `Common/RequestValidation.cs`:
  - `public interface IValidateAfterAccess;`: un marcador vacío.
  - `public sealed class RequestValidation(IServiceProvider services)`, con `Task<IResult?> ValidateAsync<T>(T request, CancellationToken ct)`. Hace lo siguiente:
    1. Resuelve `IEnumerable<IValidator<T>>`. Si no hay ninguno, devuelve `null`.
    2. Valida con cada uno y concatena los fallos.
    3. Agrupa por `PropertyName` conservando el orden de primera aparición y se queda con el primer `ErrorMessage` de cada clave.
    4. Devuelve `Results.ValidationProblem(dict)`, o `null` si no hay fallos.

    No registra nada ni usa `AttemptedValue`.
- `Common/ValidationBehavior.cs`: `ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull`. La restricción `where TRequest : notnull` es obligatoria: `IPipelineBehavior` la exige y, sin ella, con `Nullable` y `TreatWarningsAsErrors` el build falla con CS8714. Si `request is IValidateAfterAccess`, llama a `next`. Si no, llama a `RequestValidation.ValidateAsync`; si hay resultado, lo devuelve como `(TResponse)(object)result`, y si no, llama a `next`. `TResponse` no lleva restricción: la prueba de arquitectura garantiza que todo `TResponse` es `IResult`. La firma exacta de `Handle` y de `RequestHandlerDelegate` es la de MediatR 12.5.
- `Common/ValidationRules.cs`:
  - `public abstract class NexoraValidator<T> : AbstractValidator<T>`, con `RuleLevelCascadeMode = CascadeMode.Stop` en el constructor.
  - La extensión `ValidName<T>(this IRuleBuilder<T, string?> rule, int max)`, que reproduce `ValidationErrors.Name` con dos `Must` sobre el valor recortado y `WithMessage` literal.
- `Common/ApiResults.cs`: se añade `Validation(string field, string message)`, que devuelve `Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] })`. `ValidationErrors` se elimina en el incremento 7.

### Reglas para escribir validadores

- Una sola `RuleFor` por clave, en el orden de hoy.
- `.OverridePropertyName("<clave camelCase de hoy>")` en cada regla, aunque coincida con el nombre que daría FluentValidation. No se toca `ValidatorOptions.Global`, que es estado estático compartido con las pruebas.
- Condiciones con `Must`, `Must((cmd, v) => …)` o `Custom`, copiadas literalmente del código actual. No se usan `NotEmpty`, `MaximumLength`, `EmailAddress` ni `InclusiveBetween`, porque difieren con `null`, con espacios o en el formato.
- Mensajes con `WithMessage("…")` literal. Los mensajes actuales no contienen llaves, así que el formateador de FluentValidation no los altera; la prueba de contrato lo vigila.
- Sin acceso a la base de datos. Las dependencias permitidas son `TimeProvider` y `IOptions<…>`, por constructor.

### Plantilla de un slice

Ejemplo orientativo (el handler copia el cuerpo del método actual):

```csharp
namespace Nexora.Api.Channels;

public static class CreateChannel
{
    public sealed record Command(Guid ServerId, Guid UserId, string? Name, ChannelType? Type, int? Position, bool? E2ee)
        : IRequest<IResult>, IValidateAfterAccess;

    public sealed class Validator : NexoraValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Name).ValidName(100).OverridePropertyName("name");
            RuleFor(x => x.Type).Must(t => t is not null && Enum.IsDefined(t.Value))
                .WithMessage("El tipo debe ser Text o Voice.").OverridePropertyName("type");
            // position y e2ee igual, en este orden
        }
    }

    public sealed class Handler(NexoraDbContext db, RealtimeNotifier notifier, TimeProvider time, RequestValidation validation)
        : IRequestHandler<Command, IResult>
    {
        public async Task<IResult> Handle(Command command, CancellationToken ct)
        {
            var (_, error) = await ServerAccess.RequireAsync(db, command.ServerId, command.UserId, ServerRole.Admin, ct);
            if (error is not null) return error;
            if (await validation.ValidateAsync(command, ct) is { } invalid) return invalid;
            var name = command.Name!.Trim();
            // … resto idéntico a ChannelEndpoints.Create: SaveChanges → PublishAsync → Results.Created
        }
    }

    public static RouteHandlerBuilder Map(RouteGroupBuilder group) =>
        group.MapPost("", (Guid serverId, CreateChannelRequest request, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
            sender.Send(new Command(serverId, user.GetUserId(), request.Name, request.Type, request.Position, request.E2ee), ct));
}
```

Y el compositor del área:

```csharp
public static class ChannelEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}/channels").RequireAuthorization();
        ListChannels.Map(group);
        CreateChannel.Map(group);
        UpdateChannel.Map(group);
        DeleteChannel.Map(group);
    }
}
```

- Las políticas de límite por endpoint (`.RequireRateLimiting("messages")`, etc.) se aplican dentro del `Map` del slice, como hoy en la línea de cada endpoint.
- El delegado devuelve `Task<IResult>` porque `Send` es genérico. Nunca se usa `ISender.Send(object)`.

### Registro en `Program.cs` (T-05)

Junto al resto de servicios, antes de `builder.Build()` (`Program.cs:260`):

```csharp
services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<Program>();
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
});
services.AddValidatorsFromAssemblyContaining<Program>(includeInternalTypes: true);
services.AddScoped<RequestValidation>();
```

`AddHttpContextAccessor()` se añade en el incremento 5 (T-22), que es cuando hace falta.

## 1. Incremento 1: red de contrato (sin código de producción)

### Mapa de endpoints (T-01)

- `EndpointMapTests.cs` (nuevo). Con `ApiFactory`, obtiene `EndpointDataSource` del contenedor y, para cada `RouteEndpoint`, extrae:
  - el método (`HttpMethodMetadata`);
  - `RoutePattern.RawText`;
  - `IAuthorizeData` y `IAllowAnonymous`;
  - `EnableRateLimitingAttribute.PolicyName`.

  Se compara con una lista literal ordenada que se escribe a partir del código de hoy: las 49 filas de RF-05, más `/health` (anónimo), el webhook de LiveKit (`Voice/VoiceWebhook.cs`) y las rutas del hub `/hubs/chat` (el `negotiate` y la principal).

### Contrato de validación y orden (T-02)

- `ValidationContractTests.cs` (nuevo), con `World` (`Support/World.cs`) y los clientes por rol que ya usan `PermissionTests`.
- Un helper `AssertValidationAsync(response, params (string Key, string Message)[] expected)` lee el JSON y comprueba:
  - `status` 400, `title` «One or more validation errors occurred.» y `type` igual que hoy;
  - `errors` con exactamente esas claves, en ese orden, con un solo mensaje cada una.
- Casos:
  - Cada fila de RF-06, con un cuerpo que haga fallar todas las claves a la vez (y uno por mensaje alternativo en `ValidName` y `content`).
  - Cada fila de RF-07.
  - Cada endpoint H de RF-05 con no miembro → 404 y, si el rol mínimo es mayor que Member, con Member → 403, en ambos casos con un cuerpo inválido.
  - `PATCH` de canal con `e2ee` sobre un canal inexistente → 404 «El canal no existe.» (antes que el 400 de `e2ee`).
  - `POST` de mensaje en un canal de voz con contenido vacío → 400 `BadRequest` (no `ValidationProblem`).
- Los casos de contraseña errónea usan una cuenta propia del test, para no interferir con el bloqueo de otras pruebas.

### Revisión (T-03)

El `supervisor` confirma que las pruebas pasan con el código actual y que cubren todas las filas P, H y E de RF-05, RF-06 y RF-07.

## 2. Incremento 2: infraestructura y piloto (Canales y crear servidor)

- **T-04** Paquetes en `Nexora.Api.csproj`: `MediatR` 12.5.0, `FluentValidation` 12.2.0 y `FluentValidation.DependencyInjectionExtensions` 12.2.0, o la última 12.x Apache-2.0 en el momento de implementar.
- **T-05** Piezas de `Common/` y registro en `Program.cs` (ver «Diseño común»).
- **T-06** `ServerAccess.RequireAsync(db, serverId, Guid userId, minimum, ct)`. La sobrecarga de `ClaimsPrincipal` pasa a delegar en la nueva, así que hay una sola implementación. Lo mismo para `MessageSupport.RequireTextChannelAsync`.
- **T-07** Canales:
  - `Channels/ChannelSupport.cs` con `ChannelResponse`, `CreateChannelRequest`, `UpdateChannelRequest`, `ToResponse` y `MaxPosition`.
  - Slices `ListChannels`, `CreateChannel` (H), `UpdateChannel` (H y E) y `DeleteChannel`.
  - `ChannelEndpoints.cs` queda como compositor.
  - En `UpdateChannel`, el error de `e2ee` se responde con `ApiResults.Validation("e2ee", …)` después del 404 del canal.
- **T-08** `Servers/CreateServer.cs` (P). `ServerEndpoints.Map` llama a `CreateServer.Map(group)` y mantiene los otros cuatro métodos como hoy hasta el incremento 3. `ServerRequest`, `ServerResponse` y `ToResponse` pasan a `Servers/ServerSupport.cs`, y `InviteEndpoints.cs:164` apunta a `ServerSupport.ToResponse`.
- **T-09** `ValidationBehaviorTests.cs` (unitarias: sin validador, sin fallos, varios fallos en una clave, orden de claves, marcador ignorado y sin `AttemptedValue`) y `ArchitectureTests.cs`:
  - cada `AbstractValidator<T>` se resuelve desde el contenedor;
  - cada `IBaseRequest` es `IRequest<IResult>` y tiene un handler;
  - todo comando que implementa `IValidateAfterAccess` tiene al menos un `IValidator<T>` registrado (el marcador sin validador no tiene sentido y delata un validador olvidado);
  - ningún `IAcceptsMetadata.RequestType` es un `IBaseRequest`.
- **T-10** Revisión del `supervisor`.

## 3. Incremento 3: servidores, miembros e invitaciones

- **T-11** Soporte:
  - `Servers/MembershipSupport.cs` con `Revocation`, `StageExpulsion`, `MemberResponse` y `ChangeRoleRequest`. Se actualizan sus llamadas en `AccountEndpoints.cs:191,260` y `ModerationEndpoints.cs:88`, que siguen en el estilo antiguo hasta su incremento.
  - `Invites/InviteSupport.cs` con `ConsumeAsync`, `AnnounceJoinAsync`, `ServerResultAsync`, `CreateInviteRequest` e `InviteResponse`. Se actualizan sus llamadas en `AuthEndpoints.cs:69,91`.
- **T-12** Servidores: `ListServers`, `GetServer`, `RenameServer` (H) y `DeleteServer`.
- **T-13** Miembros: `ListMembers`, `LeaveServer`, `ChangeMemberRole` (H) y `KickMember`. `MemberEndpoints.cs` queda como compositor.
- **T-14** Invitaciones: `CreateInvite` (H; el validador recibe `TimeProvider`), `ListInvites`, `RevokeInvite` y `AcceptInvite`. Este último no tiene validador: el 404 por longitud del código lo devuelve el handler, igual que hoy.
- **T-15** Revisión del `supervisor`.

## 4. Incremento 4: mensajes, lectura y adjuntos

- **T-16** `MessageSupport`:
  - `ContentError(string? raw, bool hasAttachments)` → `(string Content, string? Error)`, con la misma precedencia de mensajes que `ValidateContent` (`MessageSupport.cs:78-88`), que se elimina.
  - `DefaultPageLimit` y `MaxPageLimit`. `ModerationEndpoints.cs:247-251` pasa a usarlos.
- **T-17** Mensajes:
  - `ListMessages` (H, query `before`/`limit`).
  - `CreateMessage` (H y E). El validador usa `ContentError` con `hasAttachments` = número de distintos > 0; los errores de adjuntos que dependen del estado se responden con `ApiResults.Validation("attachmentIds", …)`.
  - `EditMessage` (E). Sin validador: tras 404/403 llama a `ContentError` con los adjuntos leídos de la base de datos.
  - `DeleteMessage`.
- **T-18** Lectura: `MarkChannelRead` (H) y `GetUnread` (con `UnreadRow`, `UnreadResponse` y `CountLimit`). `ReadStateEndpoints.cs` queda como compositor de rutas sobre `app`.
- **T-19** Adjuntos: `CreateAttachment` (H; el validador recibe `IOptions<AttachmentOptions>`) y `GetAttachmentDownload`. `UploadResponse` y `DownloadResponse` siguen de primer nivel en `Nexora.Api.Attachments`.
- **T-20** Revisión del `supervisor`.

## 5. Incremento 5: auth, cuenta y avatar

- **T-21** `Auth/AuthSession.cs` con `CookieName`, `CookiePath`, `StartSessionAsync`, `BuildResponse`, `ToResponse`, `SetRefreshCookie`, `DeleteRefreshCookie`, `InvalidCredentials` y los DTO `RegisterRequest`, `LoginRequest`, `UserResponse` y `AuthResponse`. El `DummyHash` (`AuthEndpoints.cs:28`) va a `Login`.
- **T-22** Auth: `Register` (P y E; transacción con `pg_advisory_xact_lock` intacta), `Login` (P; `ILogger<TokenService>`), `RefreshSession`, `Logout` y `GetMe`.
  - `GetMe` se mapea sobre `app` con `RequireAuthorization()` y **sin** el límite `account`.
  - `Program.cs` añade `AddHttpContextAccessor()`.
- **T-23** Cuenta: `Account/AccountSupport.cs` (`DeletedDisplayName`, `DeleteConfirmation`, `WrongPassword` con `ApiResults.Validation` y los records de petición) y los slices `UpdateProfile` (P), `ChangeEmail` (P y E), `ChangePassword` (P y E), `LogoutAll` y `DeleteAccount` (P y E, con `RemoveLateMembershipsAsync` como método privado del handler y la categoría de log literal `"Nexora.Api.Account.AccountEndpoints"`).
- **T-24** Avatar:
  - `Account/AvatarSupport.cs` con `ReadBodyAsync(Stream, long? contentLength, long max, ct)`, `LockUserAsync`, `TooLarge` y `DeleteQuietlyAsync`.
  - Slices `UploadAvatar`, `RemoveAvatar` y `GetAvatar`. `GetAvatar` se mapea sobre `app` sin límite.
  - Categoría de log literal `"Nexora.Api.Account.AvatarEndpoints"`.
- **T-25** Revisión del `supervisor`.

## 6. Incremento 6: voz (HTTP) y moderación

- **T-26** Voz: `IssueVoiceToken` (`ILogger<VoiceState>`; el `try/catch` de Redis intacto), `ListVoiceStates` y `SetSelfVoiceState` (H). `VoiceWebhook.cs` no se toca.
- **T-27** Moderación: `Moderation/ModerationSupport.cs` (`Log`, `CanModerate` y `RequireVoiceTargetAsync` con `Guid userId`) y los slices `ListBans`, `BanUser`, `UnbanUser`, `VoiceMuteUser`, `VoiceUnmuteUser`, `DisconnectFromVoice`, `StopScreenShare` y `GetModerationLog` (H).
- **T-28** Revisión del `supervisor`.

## 7. Incremento 7: limpieza y documentación

- **T-29** Se eliminan:
  - `ValidationErrors`;
  - las sobrecargas de `ClaimsPrincipal` de `ServerAccess` y `RequireTextChannelAsync`;
  - los métodos privados huérfanos y los `using` sobrantes.

  Se comprueba que ningún `XxxEndpoints.cs` contiene lógica.
- **T-30** `AGENTS.md`: fila `api/` de «Arquitectura prevista», mención en «Estado» y nota en «Convenciones» (cómo añadir un endpoint). El README no cambia.
- **T-31** Verificación completa (ver «Verificación») y `node .githooks/scan-leaks.mjs --all`.
- **T-32** Revisión final del `supervisor`.

## Archivos afectados

| Área | Nuevos | Modificados o vaciados |
|---|---|---|
| Común | `Common/RequestValidation.cs`, `Common/ValidationBehavior.cs`, `Common/ValidationRules.cs` | `Common/ApiResults.cs` (`Validation`, sin `ValidationErrors`), `Program.cs` (registro), `Nexora.Api.csproj` (3 paquetes) |
| Auth | `Auth/AuthSession.cs`, `Register.cs`, `Login.cs`, `RefreshSession.cs`, `Logout.cs`, `GetMe.cs` | `Auth/AuthEndpoints.cs` (compositor) |
| Cuenta y avatar | `Account/AccountSupport.cs`, `AvatarSupport.cs`, `UpdateProfile.cs`, `ChangeEmail.cs`, `ChangePassword.cs`, `LogoutAll.cs`, `DeleteAccount.cs`, `UploadAvatar.cs`, `RemoveAvatar.cs`, `GetAvatar.cs` | `AccountEndpoints.cs`, `AvatarEndpoints.cs` (compositores) |
| Servidores y miembros | `Servers/ServerSupport.cs`, `MembershipSupport.cs`, `CreateServer.cs`, `ListServers.cs`, `GetServer.cs`, `RenameServer.cs`, `DeleteServer.cs`, `ListMembers.cs`, `LeaveServer.cs`, `ChangeMemberRole.cs`, `KickMember.cs` | `ServerEndpoints.cs`, `MemberEndpoints.cs` (compositores), `ServerAccess.cs` |
| Canales | `Channels/ChannelSupport.cs`, `ListChannels.cs`, `CreateChannel.cs`, `UpdateChannel.cs`, `DeleteChannel.cs` | `ChannelEndpoints.cs` (compositor) |
| Invitaciones | `Invites/InviteSupport.cs`, `CreateInvite.cs`, `ListInvites.cs`, `RevokeInvite.cs`, `AcceptInvite.cs` | `InviteEndpoints.cs` (compositor) |
| Mensajes | `Messages/ListMessages.cs`, `CreateMessage.cs`, `EditMessage.cs`, `DeleteMessage.cs`, `MarkChannelRead.cs`, `GetUnread.cs` | `MessageEndpoints.cs`, `ReadStateEndpoints.cs` (compositores), `MessageSupport.cs` |
| Adjuntos | `Attachments/CreateAttachment.cs`, `GetAttachmentDownload.cs` | `AttachmentEndpoints.cs` (compositor) |
| Voz | `Voice/IssueVoiceToken.cs`, `ListVoiceStates.cs`, `SetSelfVoiceState.cs` | `VoiceEndpoints.cs` (compositor) |
| Moderación | `Moderation/ModerationSupport.cs`, `ListBans.cs`, `BanUser.cs`, `UnbanUser.cs`, `VoiceMuteUser.cs`, `VoiceUnmuteUser.cs`, `DisconnectFromVoice.cs`, `StopScreenShare.cs`, `GetModerationLog.cs` | `ModerationEndpoints.cs` (compositor) |
| Pruebas (nuevas) | `EndpointMapTests.cs`, `ValidationContractTests.cs`, `ValidationBehaviorTests.cs`, `ArchitectureTests.cs` | ninguna existente |
| Documentación | — | `AGENTS.md` |

Sin cambios: `Realtime/*`, `Voice/VoiceWebhook.cs`, `Voice/*Service.cs`, `Attachments/AttachmentCleanupService.cs`, `Attachments/ObjectStorage.cs`, `Data/*`, `web/`, `desktop/` e `infra/`.

## Riesgos y mitigación

| Riesgo | Mitigación |
|---|---|
| Un 404/403 pasa a ser 400 en los endpoints con acceso previo | Marcador `IValidateAfterAccess` (RF-04) y casos «no miembro/Member + cuerpo inválido» en `ValidationContractTests` desde el incremento 1 |
| Las pruebas existentes no detectan cambios en `errors` (claves o mensajes) | Incremento 1: contrato exacto escrito y en verde **antes** de migrar |
| FluentValidation genera claves en PascalCase (`Name`) o mensajes por defecto en inglés | `OverridePropertyName` y `WithMessage` obligatorios en cada regla; la prueba de contrato falla si falta alguno |
| Un validador interno o anidado no se registra y la validación se omite en silencio | `includeInternalTypes: true` y la prueba de arquitectura que resuelve cada `AbstractValidator<T>` |
| Un handler con marcador olvida llamar a `RequestValidation` | Cada endpoint H tiene un caso 400 en `ValidationContractTests` |
| El `IResult` se serializa como JSON si el delegado devuelve `object` | `Send` genérico y la prueba de arquitectura `IRequest<IResult>` |
| Un Command se enlaza desde el cuerpo y el cliente inyecta `UserId` | Records de petición separados y prueba de arquitectura sobre `IAcceptsMetadata` |
| Se pierde el límite de peticiones o la autorización de una ruta al recomponer los grupos (p. ej. `GET /api/me` bajo el grupo con `account`) | `EndpointMapTests` con la lista literal desde el incremento 1 |
| Cambian las transacciones o el orden commit → evento | Se copia el cuerpo de cada método sin reescribirlo; revisión línea a línea del `supervisor` (RNF-03); pruebas de carrera existentes |
| `TreatWarningsAsErrors` con avisos nuevos (auditoría NuGet, nulabilidad en `RuleFor`) | Compilar tras T-04 antes de seguir; si hay un aviso de auditoría, se consulta al usuario (no se suprime) |
| Doble lectura del reloj en `CreateInvite` (validador y handler) | Diferencia de microsegundos frente a un margen de 365 días; mismo `TimeProvider`. Se documenta en el validador |
| Cambio de categoría de log por mover el código | Categorías literales y `ILogger<T>` con el mismo `T` (RNF-05) |
| Las pruebas tardan (Testcontainers) y cada incremento ejecuta la suite completa | Durante el desarrollo se usa `dotnet test --filter` sobre las clases del área; al cerrar el incremento, la suite completa |
| La licencia de MediatR cambia si se sube a la 13 | Versión fija `12.5.0` sin rango; nota en `AGENTS.md` |

## Verificación

En cada incremento, con Docker en marcha:

```
dotnet build api/Nexora.slnx
dotnet test api/Nexora.slnx
```

Además:

- `git diff --stat api/tests` solo muestra archivos nuevos.
- `git diff` de `Program.cs` solo toca el registro (incrementos 2 y 5).
- En el incremento 7, `grep -rn "ValidationErrors" api/src` sin resultados y `node .githooks/scan-leaks.mjs --all` limpio.
- Opcional, al final: `npm run test:e2e` en `web/` con la API del compose. Lo lanza el usuario; no es obligatorio porque la CI no ejecuta las e2e.

## Orden de entrega

| Incremento | Contenido | Tareas | Revisión |
|---|---|---|---|
| 1 | Red de contrato (sin producción) | T-01 a T-03 | `supervisor` |
| 2 | Paquetes, `Common/`, registro, Canales y `CreateServer` | T-04 a T-10 | `supervisor` |
| 3 | Servidores, miembros e invitaciones | T-11 a T-15 | `supervisor` |
| 4 | Mensajes, lectura y adjuntos | T-16 a T-20 | `supervisor` |
| 5 | Auth, cuenta y avatar | T-21 a T-25 | `supervisor` |
| 6 | Voz (HTTP) y moderación | T-26 a T-28 | `supervisor` |
| 7 | Limpieza y `AGENTS.md` | T-29 a T-32 | `supervisor` |

- Cada incremento deja la API compilando y con todas las pruebas en verde. Los estilos conviven mientras tanto: las áreas sin migrar siguen llamando a las utilidades ya movidas a `*Support`.
- Al `supervisor` se le pasan la petición original, este plan y los informes del `implementador`. Máximo dos vueltas de `CAMBIOS REQUERIDOS` por incremento; después se consulta al usuario.
- Orden ajustado respecto a la propuesta del usuario:
  - Se antepone la red de contrato (incremento 1).
  - El piloto incluye `CreateServer` para probar el corte del behavior.
  - Las utilidades de miembros e invitaciones se mueven en el incremento 3 porque las usan Auth, Cuenta y Moderación, que se migran después.
- Los mensajes de commit los propone el `implementador` y los ejecuta el usuario, uno por incremento y con Conventional Commits. Por ejemplo, `test(api): fijar el contrato de endpoints y validación` o `refactor(api): migrar canales a vertical slices con MediatR y FluentValidation`.
