# Vertical slices en la API: intención

Documentos relacionados: [specs.md](specs.md) · [plan.md](plan.md) · [tasks.md](tasks.md)

## Contexto

Esta documentación (intención, requisitos, diseño técnico y tareas) guía una implementación posterior. Escribir estos cuatro documentos no implementa nada. La carpeta se llama `003-vertical-slices-api` (numerada tras `002-perfil-y-cuenta`) y va en ASCII.

Petición original del usuario:

> «necesito hacer un cambio de arquitectura en el backend. el patron de diseño en la api sugiere uno tu o ir directamente por vertical slices. con la version gratuita de mediatr, y usando fluentvalidations»

Hoy `api/src/Nexora.Api` usa minimal APIs: un `XxxEndpoints.Map(app)` por área llamado desde `Program.cs:291-303`. Cada endpoint es un método estático privado que recibe `NexoraDbContext` y los servicios por inyección, valida a mano con `ValidationErrors` (`Common/ApiResults.cs:35-55`), comprueba permisos con `ServerAccess.RequireAsync` (`Servers/ServerAccess.cs:14-24`) y publica eventos de SignalR tras el commit. No hay capa de servicios ni repositorios.

## Problema

- Cada archivo `XxxEndpoints.cs` mezcla en un solo método el enlace HTTP, la validación de forma, los permisos, la persistencia y los eventos. Los archivos grandes (`ModerationEndpoints.cs`, 269 líneas; `AccountEndpoints.cs`, 275) agrupan casos de uso sin relación entre sí.
- La validación de forma es imperativa y está repetida (`if … errors.Add(…)`). No existe un punto único que la ejecute y le dé formato.
- Las utilidades compartidas viven dentro de clases de endpoints (`AuthEndpoints.StartSessionAsync`, `MemberEndpoints.StageExpulsion`, `InviteEndpoints.ConsumeAsync`, `MessageEndpoints.MaxLimit`). Por eso unas áreas dependen de los endpoints de otras.

## Objetivo

Reorganizar la API en **vertical slices**: un archivo por caso de uso, dentro de la carpeta del área. Cada archivo contiene el Command o la Query, su validador de FluentValidation, su handler de MediatR y el `Map…` del endpoint, que solo construye el comando y llama a `sender.Send(...)`. El contrato HTTP no cambia en nada.

## Resultado esperado

- 49 endpoints HTTP migrados a slices (Auth 5, Cuenta 5, Avatar 3, Servidores 5, Miembros 4, Canales 4, Invitaciones 4, Mensajes 4, Lectura 2, Adjuntos 2, Voz 3 y Moderación 8).
- MediatR 12.5.0 y FluentValidation 12.x registrados en `Program.cs`, con un `ValidationBehavior` que genera exactamente el mismo `ValidationProblem` que hoy.
- `ValidationErrors` eliminado y las utilidades compartidas en archivos de soporte de cada área.
- Las pruebas existentes de `api/tests/Nexora.Api.Tests` pasan sin modificarse. Se añaden pruebas nuevas que fijan el contrato (mapa de endpoints, cuerpos de validación y orden de comprobaciones) **antes** de empezar a mover código.
- `AGENTS.md` describe la estructura nueva.

## Decisiones del usuario

1. **Vertical slices** en `api/src/Nexora.Api`: un archivo por caso de uso dentro de la carpeta del área existente (p. ej. `Messages/CreateMessage.cs`, `Channels/CreateChannel.cs`). Cada archivo contiene el Command o la Query (record), un `AbstractValidator` de FluentValidation, el handler de MediatR y el `Map…` del endpoint, que solo hace `sender.Send(...)`.
2. **MediatR fijado en 12.5.x**, la última versión con licencia Apache 2.0 (la 13 y posteriores son comerciales). **FluentValidation y FluentValidation.DependencyInjectionExtensions 12.x** (Apache 2.0). Las versiones exactas se comprueban en NuGet al implementar; el csproj tiene `TreatWarningsAsErrors=true`.
3. **Los handlers devuelven `IResult`.** Un `ValidationBehavior` del pipeline de MediatR corta con `Results.ValidationProblem` y produce exactamente el mismo cuerpo que hoy produce `ValidationErrors`: mismas claves de campo, mismos mensajes en español y mismo status.
4. **Quedan fuera de MediatR** `Realtime/ChatHub.cs`, el webhook de LiveKit (`Voice/VoiceWebhook.cs`), los servicios en segundo plano (reconciliaciones, outbox, presencia y limpieza) y `/health`.
5. **Transacciones y eventos de SignalR explícitos** dentro de cada handler, sin `TransactionBehavior` genérico ni `INotification`, con el orden actual: commit y después `notifier.PublishAsync`. Las transacciones con `ExecuteUpdateAsync` condicional contra carreras no se tocan.
6. **FluentValidation solo valida la forma** (obligatorios, longitudes y formatos). Permisos (`ServerAccess.RequireAsync`), existencia y unicidad siguen en el handler, con el mismo orden de comprobaciones que hoy cuando ese orden afecte al código de respuesta. El orden se verifica endpoint por endpoint y queda fijado como requisito (RF-05 de [specs.md](specs.md)).
7. **Contrato HTTP idéntico**: rutas, métodos, códigos, ProblemDetails, límites de peticiones (`RequireRateLimiting`), `RequireAuthorization` y cuerpos. Las pruebas de integración existentes (241 métodos `[Fact]`/`[Theory]`, con WebApplicationFactory y Testcontainers) deben pasar sin modificarse, salvo justificación explícita.
8. **Incrementos**: paquetes, registro y área piloto (Canales); después Servidores, Miembros e Invitaciones; Mensajes (con lectura) y Adjuntos; Auth, Cuenta y Avatar; Voz (solo HTTP) y Moderación; por último, retirar `ValidationErrors` y lo que quede sin uso y actualizar la documentación. Cada incremento termina con `dotnet build` y `dotnet test` en verde y pasa por la revisión del `supervisor`.

## Decisiones por defecto

Las propone este plan; se cambian si no encajan. Se detallan en [plan.md](plan.md).

1. **Red de contrato antes de migrar.** Las pruebas existentes solo comprueban códigos de estado: no miran las claves ni los mensajes de `errors`, ni qué responde un no miembro que además envía un cuerpo inválido (`grep` sin coincidencias de `errors`, `ValidationProblemDetails` o de los mensajes en `api/tests`). Por eso el plan añade un **incremento 1 sin código de producción**: pruebas nuevas que fijan el mapa de endpoints, los cuerpos de validación y el orden de comprobaciones, y que pasan con el código actual. Los incrementos del usuario pasan a ser del 2 al 7.
2. **El piloto incluye además `POST /api/servers`.** Los cuatro endpoints de Canales comprueban el acceso antes de validar, así que ninguno pasaría por el corte del `ValidationBehavior`. `CreateServer` valida primero y prueba ese camino con HTTP real desde el primer incremento de código.
3. **Validación después del acceso, con un marcador.** En 11 de los 19 endpoints que validan, el acceso se comprueba antes que la forma (RF-05). Un behavior que validara antes del handler convertiría su 404 o 403 en 400. Esos comandos implementan `IValidateAfterAccess`: el `ValidationBehavior` los deja pasar sin validar, y el handler llama a `RequestValidation.ValidateAsync` justo después de comprobar el acceso. Validadores y formato de errores siguen siendo los mismos. La alternativa, un `AuthorizationBehavior` previo, sacaría los permisos del handler, en contra de la decisión 6 (ver Preguntas abiertas en el informe).
4. **Errores que dependen del estado, en el handler.** Las validaciones que necesitan la base de datos o Identity se quedan en el handler y responden con `ApiResults.Validation(campo, mensaje)`, que reemplaza a `ValidationErrors` en esos casos y da el mismo cuerpo. Son estas: `e2ee` en un canal de texto, el contenido al editar un mensaje que tiene adjuntos, los adjuntos inexistentes o ya usados, la contraseña actual errónea y la política de contraseñas de Identity.
5. **El comando lleva `Guid UserId`**, que el `Map…` obtiene con `principal.GetUserId()`, además de los valores de ruta y de query. El cuerpo se sigue enlazando con los records de petición actuales (mismo nombre y mismas propiedades). **Un Command nunca se enlaza directamente desde el cuerpo.**
6. **Cookies con `IHttpContextAccessor`.** Los handlers que leen o escriben la cookie `nexora_refresh` (registro, login, refresh, logout, cambio de contraseña, cerrar todas las sesiones y borrar la cuenta) usan `IHttpContextAccessor`, que se registra con `AddHttpContextAccessor()` del framework (no es un paquete nuevo).
7. **Avatar.** No existe ningún `IFormFile` ni respuesta en streaming en la API. El `PUT /api/me/avatar` lee el cuerpo crudo: su comando lleva `Stream Body`, `long? ContentLength` y `string? ContentType`, y el handler lo lee con el mismo tope que hoy.
8. **Formato de las reglas.** Las reglas usan `Must`/`Custom` copiando literalmente la condición actual, `OverridePropertyName("<clave>")` con la clave de hoy y `WithMessage` con el texto de hoy. Hay una clase base `NexoraValidator<T>` con `RuleLevelCascadeMode = Stop` y una extensión `ValidName(max)` que sustituye a `ValidationErrors.Name`. Se evitan los validadores predefinidos (`NotEmpty`, `MaximumLength`…) porque su semántica difiere de la actual con espacios y `null`.
9. **Estructura de archivos.** Cada slice es una clase estática pública con tipos anidados públicos (`CreateChannel.Command`, `.Validator`, `.Handler` y `Map`). Cada `XxxEndpoints.Map(app)` queda como compositor del área: crea los grupos con su `RequireAuthorization` y su `RequireRateLimiting` y llama al `Map` de cada slice. Así `Program.cs:291-303` no cambia. Las utilidades compartidas pasan a `<Área>Support.cs`.
10. **Versiones comprobadas en NuGet al redactar el plan** (se vuelven a comprobar al implementar): MediatR **12.5.0**, con `licenseExpression` Apache-2.0 (la 13.0.0 ya no declara licencia Apache), y FluentValidation y FluentValidation.DependencyInjectionExtensions **12.2.0**, ambas Apache-2.0.
11. `ServerAccess.RequireAsync` y `MessageSupport.RequireTextChannelAsync` ganan una sobrecarga con `Guid userId`. La de `ClaimsPrincipal` se retira en el último incremento.
12. Las categorías de log y los mensajes de log no cambian. Por ejemplo, `"Nexora.Api.Account.AccountEndpoints"` y `"Nexora.Api.Account.AvatarEndpoints"` se conservan como texto literal aunque la clase cambie, junto con `ILogger<TokenService>` y `ILogger<VoiceState>`.
13. El README no describe la estructura interna de la API (solo configuración, pruebas y contratos), así que no se toca. Solo se actualiza `AGENTS.md`.

## Principios

- **Comportamiento idéntico.** Es una refactorización: ningún cliente (web, escritorio ni pruebas) nota diferencia.
- Probar el contrato **antes** de mover código y que esas pruebas pasen también con el código actual.
- Sin dependencias adicionales fuera de las tres pedidas (AGENTS.md, «Convenciones»).
- Sin abstracciones de más: sin repositorios, sin servicios de aplicación, sin `TransactionBehavior`, sin `INotification` y sin un behavior de log (los comandos llevan contraseñas).
- Privacidad: ni el pipeline ni los validadores registran el contenido de los comandos ni devuelven `AttemptedValue`. Los usuarios se identifican por su ID (AGENTS.md, «Credenciales y PII»).
- Datos ficticios en pruebas y documentación (`usuario@example.com`).

## Fuera de alcance

- `Realtime/ChatHub.cs`, `Voice/VoiceWebhook.cs` (`VoiceWebhookEndpoint`), los servicios en segundo plano (`GroupReconciliationService`, `PresenceHeartbeatService`, `VoiceReconciliationService`, `VoiceCleanupService`, `AttachmentCleanupService` y `StorageInitializer`) y `/health` (`Program.cs:285-289`).
- Cambios en `web/`, `desktop/` o `infra/`, y cambios en las e2e.
- Endpoints nuevos, campos nuevos, cambios de códigos o de mensajes, y OpenAPI o Swagger.
- Migraciones o cambios del modelo de datos.
- Patrón Result o excepciones de dominio en lugar de `IResult`.
- Modificar las pruebas existentes, salvo justificación explícita aprobada por el usuario.

## Referencias

- Plan de referencia de estilo: `.claude/plans/002-perfil-y-cuenta/`.
- Arquitectura y fases: `plan-arquitectura-y-fases.md`.
- Convenciones, comandos y política de credenciales y PII: `AGENTS.md`.
- Consumo de los errores de validación en el cliente: `web/src/api/errors.ts:28-31` (`field()` toma el primer mensaje) y `:52-59` (normaliza las claves a camelCase).
