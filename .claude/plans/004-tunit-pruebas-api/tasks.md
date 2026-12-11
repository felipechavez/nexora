# Pruebas de la API con TUnit: tareas

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [plan.md](plan.md)

Estado: incremento 1 hecho y aprobado (T-01 a T-04). Incremento 2 en curso: T-05 a T-08 hechas (infraestructura, soporte y lotes A y B; 237 casos convertidos, en verde); T-09 a T-12 hechas (lotes C y D, cierre y comparación de casos) y T-13 hecha: con tandas de 4 la media fue 1,76 veces; el usuario eligió la contingencia 1 y aceptó las tandas de 6 con 1,55 veces (2026-12-11); T-14 a T-18 hechas (revisión del `supervisor` aprobada en dos rondas, comentario de CI, documentación, regla de cobertura y verificación final); queda T-19. Commit de referencia (`<ref>`, sustituye a `ddce952`): `build(api): actualizar paquetes e imágenes de .NET a las últimas versiones estables`, hecho por el usuario: `a108fc7`. Empieza cuando el incremento 1 del plan 003 está aprobado y con commit; al terminar se retoma el plan 003 en su incremento 2. Rutas de pruebas relativas a `api/tests/Nexora.Api.Tests/`. Verificación común **al cerrar cada incremento** (no cada tarea), con Docker en marcha: `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx` en verde, sin cambios en `api/src` (RNF-01). Dentro del incremento 2, el proyecto no compila entre T-05 y T-06: se han quitado los paquetes de xUnit y el soporte aún no se ha convertido. Desde T-06, cada lote termina compilando y en verde sobre lo que ya está convertido. Los mensajes de commit siguen Conventional Commits, no llevan atribución a IA y los ejecuta el usuario.

## 1. Línea base (sin cambios en `api/`)

- [x] **T-01** Precondiciones y versiones.
  - Requisitos: RF-08, RNF-02.
  - Archivos: ninguno (comprobación). La versión elegida se anota en esta tarea.
  - Dependencias: T-03 del plan 003 aprobada por el `supervisor` y con commit del usuario. Cumplido: commit `eed0350`. La referencia de este plan era `ddce952`; pasa a ser el commit de referencia `build(api): actualizar paquetes e imágenes de .NET a las últimas versiones estables` (ver el estado al inicio).
  - Hecho cuando:
    - `git status` no muestra cambios en `api/` ni en `.github/`;
    - nuget.org confirma la última versión estable 1.x de `TUnit.Engine` y `TUnit.Assertions` (1.91.0 desde 2026-12-10; la 1.90.6 era la última al redactar), con licencia MIT y dependencias transitivas MIT en `net10.0`;
    - la versión queda anotada aquí. Si es posterior a 1.90.6, se indica qué cambia según sus notas de versión. **Versión elegida (decisión del usuario): 1.91.0.**
  - Notas (2026-12-11): `git status` sin cambios en `api/` ni en `.github/`. Versión elegida por el usuario: **TUnit 1.91.0** (publicada el 2026-12-10). Los spikes del `planificador` y del `supervisor` se hicieron con la 1.90.6; el piloto T-07 valida la 1.91.0. `TUnit.Engine`, `TUnit.Assertions` y `TUnit.Core` 1.91.0: licencia MIT (nuget.org); ninguna dependencia de `CodeCoverage` ni de `Telemetry`; las de `TUnit.Engine` son `TUnit.Core`, `Microsoft.Testing.Platform` 2.5.3, `.MSBuild` 2.5.3 y `TrxReport.Abstractions` 2.5.3. Notas de la v1.91.0 (GitHub, thomhurst/TUnit) frente a la 1.90.6: sin cambios incompatibles con el plan; correcciones de aserciones (semántica And/Or al mapear el contexto, escape de literales en los generadores), poda de la detección por filtro de nodos (rendimiento, afecta a `--treenode-filter` sin cambiar su sintaxis), cambios de informes y de CI y actualización de dependencias; nada anunciado sobre `ClassDataSource`, `SharedType`, `ParallelGroup`, `NotInParallel`, `ParallelLimiter`, `IAsyncInitializer` ni analizadores. No se probó la 1.91.0: lo valida T-07.
  - Nota sobre el commit de referencia `a108fc7` (observada por el `supervisor`): añade `Microsoft.Bcl.Cryptography` 10.0.16 como referencia directa nueva en `api/src/Nexora.Api/Nexora.Api.csproj:17`. El mensaje del commit no tiene cuerpo y el código no la usa directamente (`grep` sin usos en `.cs`). `dotnet list api/src/Nexora.Api package --include-transitive --vulnerable` no informa de paquetes vulnerables en el estado actual. La referencia ya llegaba de forma transitiva: `Microsoft.IdentityModel.Tokens` 8.23.0 depende de `Microsoft.Bcl.Cryptography` 10.0.16. Motivo (confirmado por el usuario): se fijó como referencia directa para alinearlo con la familia 10.0.16; ya llegaba de forma transitiva por `Microsoft.IdentityModel.Tokens`. No afecta a este plan.
- [x] **T-02** Ejecución de la línea base con xUnit.
  - Requisitos: RF-07, RNF-06.
  - Archivos: ninguno en el repositorio. El TRX va al scratchpad.
  - Dependencias: T-01.
  - Hecho cuando (referencia: 435 casos, según la revisión del incremento 1 del plan 003): `dotnet test api/Nexora.slnx --logger "trx;LogFileName=xunit.trx" --results-directory <scratchpad>/linea-base` termina con 0 errores y 0 omitidos, y aquí quedan anotados el total de casos y la duración. Si algún caso falla, se detiene el plan y se informa: la línea base debe estar en verde.
  - Notas (2026-12-11, repetida tras actualizar los paquetes): línea base con xUnit en `ddce952` más la actualización de paquetes de `api/` y `dotnet-tools.json`, es decir, el contenido del commit de referencia (sin commit al medir; `Microsoft.NET.Test.Sdk` 18.13.0, `xunit.runner.visualstudio` 4.0.2, `coverlet.collector` 10.1.1 y familia .NET 10.0.16): **435 superados, 0 con error, 0 omitidos, total 435**, duración **1 m 3 s** según `dotnet test` (1 m 11 s con compilación, partiendo de `dotnet clean`). El TRX tiene 435 resultados, todos `Passed`, y no se versiona. Una ejecución anterior con los mismos paquetes también dio 435 en verde. Sustituye a la medición con los paquetes antiguos (1 m 14 s; 1 m 26 s con compilación).
- [x] **T-03** Lista normalizada de casos de xUnit.
  - Nota (2026-12-11): la composición de tandas de 4 de esta tarea fue sustituida por tandas de 6 (T1, T2 y T3, ver T-13), por decisión del usuario tras medir 1,76 veces con tandas de 4; el orden por duración de esta línea base sigue siendo el criterio.
  - Requisitos: RF-07, RNF-05.
  - Archivos: `.claude/plans/004-tunit-pruebas-api/casos-xunit.txt` (nuevo).
  - Dependencias: T-02.
  - Hecho cuando:
    - el archivo sigue el formato de RF-07: una línea por caso, ordenada, con el resumen por clase al final y sin nombres de equipo, de usuario ni rutas;
    - el total coincide con el recuento estático (`[Fact]` + filas de `[InlineData]` + 40 de `Hierarchy()`);
    - el script de normalización se queda en el scratchpad;
    - aquí quedan anotadas la duración por clase del TRX y la composición de las tandas de RF-04: las 18 clases con fixture ordenadas por duración, de mayor a menor, y agrupadas de 4 en 4.
  - Notas (2026-12-11): `casos-xunit.txt` tiene 435 casos en 32 clases, más el resumen por clase. Coincide con el recuento estático: 290 `[Fact]` + 105 filas de `[InlineData]` + 40 de `Hierarchy()` = 435. Sin casos duplicados y sin anomalías de normalización. El script de normalización queda en el scratchpad. Regenerada tras actualizar los paquetes: la lista es idéntica a la anterior.
  - Duración por clase (suma de las duraciones de sus casos en el TRX, en segundos; no incluye el arranque de la fixture; solo informativa para componer tandas; varía entre ejecuciones). Clases con fixture: ValidationContractTests 56,4; ModerationTests 48,1; PermissionTests 33,9; MessageTests 24,3; AccountTests 23,5; InviteTests 17,1; HubTests 16,3; VoiceTokenTests 14,9; AttachmentTests 14,2; VoiceStateTests 11,7; AvatarTests 11,1; AuthTests 10,7; ChannelE2eeTests 8,7; UnreadTests 6,8; IsolationTests 5,3; JwtValidationTests 3,0; PresenceReaperTests 2,4; EndpointMapTests 0,7. Clases sin fixture: VoiceWebhookTests 39,5; HubResilienceTests 32,4; RevocationTests 30,8; GroupOperationTimeoutTests 24,7; VoiceReconcileTests 24,3; LiveKitRealTests 19,6; VoiceRevocationTests 18,5; TwoInstanceTests 17,0; LogPrivacyTests 12,7; ForwardedHeadersTests 7,2; ModerationLiveKitFailureTests 6,9; MetricsTests 5,5; RequestLogPrivacyTests 0,1; AvatarImagesTests 0,0.
  - Tandas de RF-04 (18 clases con fixture, de mayor a menor duración, de 4 en 4): **T1** ValidationContractTests, ModerationTests, PermissionTests, MessageTests; **T2** AccountTests, InviteTests, HubTests, VoiceTokenTests; **T3** AttachmentTests, VoiceStateTests, AvatarTests, AuthTests; **T4** ChannelE2eeTests, UnreadTests, IsolationTests, JwtValidationTests; **T5** PresenceReaperTests, EndpointMapTests. **Actualizado (2026-12-11):** composición vigente con tandas de 6, ver T-13 (el usuario aceptó la contingencia 1).
- [x] **T-04** Revisión del `supervisor` del incremento 1.
  - Requisitos: RF-07, RF-08, RF-09.
  - Archivos: ninguno (revisión).
  - Dependencias: T-01 a T-03.
  - Hecho cuando: el informe es `APROBADO` y confirma que `casos-xunit.txt` cuadra con el código (por clase y por método parametrizado) y que en `api/` no hay más cambios que la actualización de paquetes e imágenes del commit de referencia (csproj de la API y de pruebas, `api/Dockerfile`), sin código de pruebas ni de producción. El informe dice cómo queda RF-09; en este incremento no hay código nuevo, así que no aplica.
  - Notas (2026-12-11): `APROBADO`. 435 de 435 en verde, build sin advertencias y `scan-leaks` limpio.

## 2. Migración a TUnit

- [x] **T-05** Infraestructura.
  - Requisitos: RF-01, RF-02, RF-04, RNF-02.
  - Archivos: `global.json` (nuevo, en la raíz); `Nexora.Api.Tests.csproj`; `Support/TestExecution.cs` (nuevo).
  - Dependencias: T-04 y el commit de referencia hecho por el usuario (sin él no hay `<ref>` contra el que comprobar RNF-01).
  - Hecho cuando:
    - el `global.json` es el de plan.md;
    - el csproj tiene los seis paquetes de plan.md: los dos de TUnit con la versión de T-01 y los cuatro que se quedan con la del commit de referencia (`Microsoft.AspNetCore.Mvc.Testing` y `Microsoft.AspNetCore.SignalR.Client` 10.0.16, `Testcontainers.*` 4.17.0), sin bajar ninguna;
    - el csproj no tiene `<Using Include="Xunit" />` y lleva un `ItemGroup` temporal con `<Compile Remove>` para cada archivo `*Tests.cs`;
    - `TestExecution.cs` declara `ProcessorCountLimit`, el `ParallelLimiter` de ensamblado y las constantes de `Tandas` de T-03;
    - la restauración no muestra avisos de auditoría. Si los muestra, se consulta al usuario;
    - no se exige compilar: el proyecto vuelve a compilar en T-06.
  - Notas (2026-12-11): `global.json` en la raíz, csproj con los seis paquetes (los cuatro que se quedan sin cambios de versión y `TUnit.Engine` y `TUnit.Assertions` 1.91.0), sin `Using Xunit` y con `Compile Remove` para los 26 archivos `*Tests.cs`. `Support/TestExecution.cs` con `ProcessorCountLimit` y `Tandas.T1` a `T5`. `dotnet restore api/Nexora.slnx` sin avisos de auditoría (NU19xx) y `dotnet list ... package --vulnerable` sin paquetes vulnerables. `dotnet list api/tests/Nexora.Api.Tests package --include-transitive` no muestra `CodeCoverage`, `Telemetry` (de Microsoft.Testing) ni `ApplicationInsights`; solo salen los `OpenTelemetry.*` que ya traía `Nexora.Api`.
- [x] **T-06** Soporte.
  - Requisitos: RF-03, RF-06.
  - Archivos: `Support/ApiFactory.cs`, `Support/World.cs`, `Support/HubProbe.cs`; `Support/FixedTime.cs` (nuevo).
  - Dependencias: T-05.
  - Hecho cuando:
    - `ApiFactory` implementa `IAsyncInitializer` (con `using TUnit.Core.Interfaces;`), con `InitializeAsync` intacto y sin `IAsyncLifetime.DisposeAsync`;
    - las aserciones del soporte usan `await Assert.That`;
    - `AssertNoneAsync` asegura fuera del `lock`;
    - `Support/FixedTime.cs` existe con la firma de plan.md;
    - el proyecto compila con todas las pruebas excluidas.
  - Notas (2026-12-11): hecho según plan.md. `ApiFactory` pasa a `IAsyncInitializer` y pierde `IAsyncLifetime.DisposeAsync`; aserciones de `ApiFactory` (2) y `World` (3) convertidas; `HubProbe.AssertNoneAsync` copia bajo el `lock` y asegura fuera; `Support/FixedTime.cs` nuevo. `dotnet build api/Nexora.slnx`: 0 advertencias, 0 errores, con todas las pruebas excluidas.
- [x] **T-07** Lote A (piloto): `PermissionTests`, `IsolationTests`, `EndpointMapTests` y `AvatarImagesTests`.
  - Nota (2026-12-11): el límite de ≤ 4 fábricas de clase vivas y los «5 tandas» de esta tarea pasan a ≤ 6 y 3 tandas por la decisión de T-13 (tandas de 6 aceptadas con 1,55 veces); lo medido aquí con tandas de 4 y de 2 se conserva como historia.
  - Requisitos: RF-01, RF-03, RF-04, RF-05, RF-06.
  - Archivos: `PermissionTests.cs`, `IsolationTests.cs`, `EndpointMapTests.cs`, `AvatarImagesTests.cs`; csproj (se quitan sus exclusiones).
  - Dependencias: T-06.
  - Hecho cuando:
    - las cuatro clases compilan y pasan con `dotnet test api/Nexora.slnx`;
    - el número de casos de cada clase coincide con `casos-xunit.txt`;
    - consta en el informe que `dotnet test` falla sin el `global.json` (se ejecuta desde un directorio de trabajo fuera del repositorio) y que una aserción sin `await` da `TUnitAssertions0002` (prueba local, sin dejarla en el código);
    - las clases con fixture del lote llevan su tanda. Un contador temporal en `ApiFactory` (plan.md, «Por qué este paralelismo») muestra que sus fixtures se crean al empezar la tanda y se liberan al terminarla; el resultado queda en el informe y el contador se retira antes de cerrar el lote;
    - si algo contradice el diseño de plan.md, en especial las tandas, se para y se pide la revisión del piloto al `supervisor`. Si hace falta, se consulta al usuario con la «Contingencia».
  - Notas (2026-12-11), TUnit 1.91.0, SDK local: **46 de 46 en verde, 0 errores, 0 omitidos, 29 s** (30 s con el resumen). Casos por clase frente a `casos-xunit.txt`: `PermissionTests` 39/39, `IsolationTests` 2/2, `EndpointMapTests` 1/1, `AvatarImagesTests` 4/4. Aserciones antes y después iguales (20/20, 12/12, 3/3, 14/14). `EndpointMapTests` usa `IsEquivalentTo(..., CollectionOrdering.Matching)` en la lista ordenada; los tres `void` pasan a `async Task`; el helper `AssertStatus` de `PermissionTests` es `async Task` con `await` en sus llamadas. El diseño se confirma, sin contradicciones:
    - **Sin `global.json`:** `dotnet test D:/Desarrollo/nexora/api/Nexora.slnx --no-build` lanzado desde un directorio fuera del repositorio (scratchpad) falla con «Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK and later» (`Microsoft.Testing.Platform.MSBuild.targets(395,5)`).
    - **Aserción sin `await`:** prueba local en `AvatarImagesTests` (se quitó un `await`): `error TUnitAssertions0002: Assert statements must be awaited` más `CS4014`; el archivo se restauró y no queda nada en el código.
    - **Tandas (contador temporal en `ApiFactory`, ya retirado):** con las tres clases del piloto con fixture (una por tanda: T5, T4 y T1; TUnit las ejecutó en ese orden, una tras otra), las fixtures se inicializaron al empezar cada tanda y se liberaron justo al terminar (p. ej. `EndpointMapTests` terminó a 04:32:24.956 y su fábrica se liberó a las 04:32:25.022; la siguiente se inicializó a 04:32:25.025). Máximo de fábricas de clase **inicializadas** vivas: 1 en el piloto. Detalle importante: TUnit **construye** las instancias de `ApiFactory` de todas las clases al arrancar (el contador sobre el constructor midió 3 vivas desde el inicio), pero no las inicializa hasta empezar su tanda: el constructor no reserva recursos (ni base de datos ni host), así que lo que importa para RF-04 (inicialización y liberación) se comporta como en el proyecto desechable. En la ejecución del lote B (con tandas de 2 clases), el contador dio máximo 2 fábricas de clase vivas por tanda, y los casos con fábrica propia (`AccountTests`, `AuthTests`, `ValidationContractTests`) sumaron como mucho una; máximo total 3.
    - `TUnit` 1.91.0 compila y ejecuta el piloto sin diferencias respecto a la 1.90.6 en lo que usa este plan.
- [x] **T-08** Lote B: `AuthTests`, `AccountTests`, `JwtValidationTests`, `AvatarTests`, `InviteTests` y `ValidationContractTests`.
  - Requisitos: RF-03, RF-04, RF-05, RF-06.
  - Archivos: esos seis archivos; csproj (exclusiones).
  - Dependencias: T-07.
  - Hecho cuando: compilan y pasan junto con el lote A; `ValidationContractTests` usa `Support/FixedTime` y ya no tiene `FrozenTime` (`:845`); `CreateInvite_caducidad_en_la_frontera_exacta_con_reloj_fijo` sigue en verde; los casos por clase coinciden con la línea base; `AvatarTests.cs:162` (`byte[]`) usa `IsEquivalentTo(..., CollectionOrdering.Matching)`; `ValidationContractTests` conserva el orden de las tuplas con `CollectionOrdering.Matching` (`ValidationContractTests.cs:61`).
  - Notas (2026-12-11): **237 de 237 en verde (lotes A y B juntos), 0 errores, 0 omitidos, 1 m 8 s.** Casos por clase frente a `casos-xunit.txt`: `AuthTests` 20/20, `AccountTests` 25/25, `JwtValidationTests` 8/8, `AvatarTests` 10/10, `InviteTests` 10/10, `ValidationContractTests` 118/118 (más los cuatro del lote A: 39, 2, 1 y 4); ningún método con distinto número de casos. Build sin advertencias. `FrozenTime` se eliminó (usa `Support/FixedTime`). Conversiones destacadas: `AvatarTests` (`byte[]`) con `IsEquivalentTo(..., Matching)`; `ValidationContractTests` conserva el orden de las tuplas y de las claves con `Matching`; `AuthTests` (lista de estados del límite de peticiones) con `IsEquivalentTo(..., Matching)` (la primera ejecución falló porque `IsEqualTo` compara listas por referencia; es el comportamiento documentado en RF-06, no un fallo de la prueba); los dos `Assert.All` de `InviteTests` y el de `ValidationContractTests` pasan a `foreach` (una aserción menos por cada anidada: 36 a 34 y 56 a 55); `Assert.True/False(cond, mensaje)` pasa a `IsTrue()/IsFalse().Because(mensaje)` para conservar el mensaje; `ThrowsAnyAsync<Exception>` a `Throws<Exception>()` y `Assert.Single(c, predicado)` a `HasSingleItem(predicado)`. Con tandas de 2 clases, las dos clases de cada tanda corrieron en paralelo y las tandas, una tras otra.
- [x] **T-09** Lote C: `MessageTests`, `UnreadTests`, `AttachmentTests`, `ChannelE2eeTests`, `HubTests.cs` (3 clases), `HubResilienceTests.cs` (2), `RevocationTests.cs` (3), `ForwardedHeadersTests` y `MetricsTests`.
  - Requisitos: RF-03, RF-04, RF-05, RF-06.
  - Archivos: esos nueve archivos; csproj (exclusiones).
  - Dependencias: T-08.
  - Hecho cuando:
    - compilan y pasan con los lotes anteriores;
    - `ThrowsAsync<HubException>` pasa a `ThrowsExactly<HubException>`;
    - `HubTests.cs` usa `Support/FixedTime` y ya no tiene su `FixedTime` privado (`:307`); `PresenceReaperTests` sigue en verde;
    - `Assert.IsType` pasa a `IsOfType(typeof(T))` (corregido en la revisión T-14: `IsTypeOf<T>` de TUnit acepta derivadas);

    - `Sanear_nombres` (`AttachmentTests.cs:284`) pasa a `async Task` con sus 5 filas, y `Sanear_acota_la_longitud_conservando_la_extension` (`:287`) pasa a `async Task`;
    - `AttachmentTests.cs:73` (`byte[]`) usa `IsEquivalentTo(..., CollectionOrdering.Matching)`, y `ChannelE2eeTests.cs:153` usa `DoesNotContain(...).IgnoringCase()`;
    - los casos por clase coinciden.
  - Notas (2026-12-11): hecho con `conv.py` y revisión manual de colecciones, excepciones y `Assert.All/Single`. Conversiones destacadas: `ThrowsAsync<HubException>` a `Assert.That(() => ...).ThrowsExactly<HubException>()` (`HubTests`, `HubResilienceTests`); `ThrowsAny/ThrowsAnyAsync<Exception>` a `Assert.That(() => ...).Throws<Exception>()` (`ForwardedHeadersTests`, `MetricsTests`, que lee la excepción con `error!`, y `RevocationTests`); `Assert.IsType` a `IsTypeOf` (con `anonymous!` en el cast posterior; corregido en la revisión T-14 a `IsOfType(typeof(T))`, porque `IsTypeOf<T>` acepta derivadas); `Assert.True(cond, mensaje)` a `IsTrue().Because(mensaje)`; `Assert.All` de `MessageTests` a `foreach`; `Sanear_nombres` pasa a `async Task` con sus 5 filas y `Sanear_acota_la_longitud_conservando_la_extension` también (ambos eran `void`); `AttachmentTests` (`byte[]`) con `IsEquivalentTo(..., CollectionOrdering.Matching)`; `ChannelE2eeTests` con `DoesNotContain(...).IgnoringCase()`; todas las comparaciones de secuencias con `IsEquivalentTo(..., Matching)`, también `Order()` en `MessageTests` (se conserva en los dos lados). `HubTests` usa `Support/FixedTime` y ya no tiene su clase privada; `PresenceReaperTests` en verde. Los lotes C y D se compilaron y ejecutaron juntos (ver T-10).
- [x] **T-10** Lote D: `VoiceTokenTests`, `VoiceStateTests`, `VoiceWebhookTests`, `VoiceReconcileTests`, `VoiceRevocationTests`, `ModerationTests.cs` (2 clases) y `LiveKitRealTests`.
  - Requisitos: RF-03, RF-04, RF-05, RF-06.
  - Archivos: esos siete archivos; csproj (exclusiones).
  - Dependencias: T-09.
  - Hecho cuando: `Hierarchy()` es `IEnumerable<Func<(…)>>` con 40 elementos y `[MethodDataSource]`; `ModerationTests.cs:231` usa `DoesNotContain(...).IgnoringCase()`; los `Assert.Single` anidados de `LiveKitRealTests.cs:135,201-226` se sacan a una variable; los dos casos de `LiveKitRealTests` pasan con LiveKit real; los casos por clase coinciden.
  - Notas (2026-12-11): `Hierarchy()` es `IEnumerable<Func<(string Action, Who Caller, Who Target, HttpStatusCode Status)>>` con `yield return () => (...)` y la prueba lleva `[MethodDataSource(nameof(Hierarchy))]`: 40 casos (`ModerationTests` 58/58). `ModerationTests` (`:231`) usa `DoesNotContain(...).IgnoringCase()`. Los `Assert.Single` anidados de `LiveKitRealTests` y de `ModerationTests` (tres con `Assert.Equal(accion, Assert.Single(...).Action)`) se sacan a una variable con `HasSingleItem()` y la aserción sobre su propiedad; `Assert.All` de `ModerationTests`, `VoiceReconcileTests` (2) y `VoiceWebhookTests` pasan a `foreach` con una aserción; `Assert.Equal` con `.ToArray()`/listas ordenadas, a `IsEquivalentTo(..., Matching)`; el multilínea de `ModerationTests` (orden de acciones del registro) conserva su comentario. `Assert.DoesNotContain("camera", ...)` de `VoiceTokenTests` se corrigió a mano (el convertidor lo invertía por la lambda del segundo argumento). Los dos casos de `LiveKitRealTests` pasan con LiveKit real. Con lotes A a D: **435 de 435 en verde, 0 errores, 0 omitidos, 1 m 53 s** (`dotnet test`; 1 m 56 s con la orden completa), build sin advertencias. Casos por clase y por método iguales a `casos-xunit.txt` (`cmp.py`): ningún método distinto.
- [x] **T-11** Cierre de la conversión.
  - Nota (2026-12-11): la medición de 1 m 53 s (1,76 veces, tandas de 4) provocó la contingencia 1; con tandas de 6 se aceptó 1,55 veces (ver T-13). `grep` de tandas de este cierre: el máximo vigente por tanda es 6 clases.
  - Requisitos: RF-02, RF-03, RF-04, RF-05, RF-06, RNF-01, RNF-02.
  - Archivos: csproj (sin el `ItemGroup` temporal).
  - Dependencias: T-10.
  - Hecho cuando:
    - el `grep` de restos de xUnit y de `Compile Remove` de plan.md («Verificación») no devuelve nada;
    - el número de `[NotInParallel(nameof(` es igual al de clases con `[Test]`;
    - las 18 clases con fixture tienen su `[ParallelGroup(Tandas.Tn)]`, ninguna tanda pasa de 4 clases, ninguna clase sin fixture tiene tanda y no queda el contador temporal; (Con la decisión del 2026-12-11, el máximo vigente es 6.)
    - no hay supresiones de analizadores nuevas;
    - `dotnet list ... package --include-transitive` no muestra `CodeCoverage`, `Telemetry` ni `ApplicationInsights`;
    - build sin advertencias y suite completa en verde;
    - `git diff --stat <ref>` (commit de referencia) sin `api/src`;
    - los huecos evidentes de RF-09 vistos al convertir (lotes A a D) quedan en «Deuda de cobertura», sin cubrirlos.
  - Notas (2026-12-11): `ItemGroup` temporal y su comentario eliminados del csproj. `grep -rn "Xunit\|\[Fact\|\[Theory\|InlineData\|MemberData\|IClassFixture\|IAsyncLifetime\|Compile Remove" api/tests --include=*.cs --include=*.csproj` (sin `bin/` ni `obj/`): sin resultados. `[NotInParallel(nameof(` aparece 32 veces y hay 32 clases con `[Test]` (en 26 archivos). 18 clases con `[ClassDataSource<ApiFactory>]` y 18 `[ParallelGroup(Tandas.Tn)]` (composición histórica de tandas T1 a T5 de 4, sustituida por T1 a T3 de 6, ver T-13: T1 4, T2 4, T3 4, T4 4, T5 2; `PresenceReaperTests` en T5 con `EndpointMapTests`), ninguna clase sin fixture con tanda y sin contador temporal (`grep` de `TempFactoryCounter` y `TEMPORAL-CONTADOR` en `api/`, sin resultados). Sin supresiones: no hay `#pragma`, `SuppressMessage` ni `NoWarn` en las pruebas ni en el csproj. `dotnet list api/tests/Nexora.Api.Tests package --include-transitive`: ni `CodeCoverage`, ni `Microsoft.Testing.Extensions.Telemetry` ni `ApplicationInsights`; solo los `OpenTelemetry.*` que ya traía `Nexora.Api`. `dotnet build api/Nexora.slnx`: 0 advertencias, 0 errores. `git diff --stat a108fc7` sin `api/src` ni `api/Dockerfile`. Suite completa: ver T-13 (435 de 435 en las tres ejecuciones). Deuda de cobertura: ninguna vista al convertir.
- [x] **T-12** Comparación de casos y de aserciones.
  - Requisitos: RF-07, RNF-04, RNF-05.
  - Archivos: `.claude/plans/004-tunit-pruebas-api/casos-tunit.txt` (nuevo).
  - Dependencias: T-11.
  - Hecho cuando:
    - `casos-tunit.txt` tiene el mismo total y los mismos casos por método que `casos-xunit.txt`, y las líneas con argumentos coinciden tras normalizar (las diferencias solo de formato se listan en el informe);
    - el informe incluye una tabla por archivo con las aserciones antes (`Assert.`, en el commit de referencia) y después (`Assert.That(`), y explica cada diferencia;
    - todas las llamadas a `IsEquivalentTo(` llevan `CollectionOrdering.Matching`.
    - punto de cuidado: en `casos-xunit.txt:361` la fila `[InlineData("")]` de `Register_contrasena_ausente` sale como `()`. Comprobar que en TUnit no se confunde con la fila `null` (línea 362): son dos casos distintos.
  - Notas (2026-12-11): `casos-tunit.txt` (435 casos, 32 clases, mismo formato que `casos-xunit.txt`) es **idéntico** a `casos-xunit.txt` tras normalizar (`diff` sin salida). Las diferencias solo de formato, ya normalizadas: TUnit sustituye el `.` de los argumentos de texto por el punto medio `·` (U+00B7) y escribe el carácter de control U+0001 sin escapar (xUnit lo escribe `\u0001`); afectan a 15 casos (`AttachmentTests.Sanear_nombres` 5, `ValidationContractTests.CreateServer_nombre_invalido` 3, `Register_correo_invalido` 1, `Register_nombre_invalido` 3 y `UpdateProfile_nombre_invalido` 3). `Register_contrasena_ausente()` (cadena vacía) y `Register_contrasena_ausente(null)` son dos casos distintos en TUnit (`casos-tunit.txt:361-362`). Todas las llamadas a `IsEquivalentTo(` (29) llevan `CollectionOrdering.Matching` (la de `ModerationTests.cs:419` lo lleva en la línea siguiente).
    - Aserciones por archivo, antes (`Assert.` en `a108fc7`) y después (`Assert.That(`): AccountTests 119/119; AttachmentTests 72/72; AuthTests 50/50; AvatarImagesTests 14/14; AvatarTests 47/47; ChannelE2eeTests 37/37; EndpointMapTests 3/3; ForwardedHeadersTests 15/15; HubResilienceTests 22/22; HubTests 43/43; **InviteTests 36/34**; IsolationTests 12/12; JwtValidationTests 8/8; LiveKitRealTests 42/42; **MessageTests 84/83**; MetricsTests 8/8; **ModerationTests 157/156**; PermissionTests 20/20; RevocationTests 37/37; UnreadTests 28/28; **ValidationContractTests 56/55**; **VoiceReconcileTests 20/18**; VoiceRevocationTests 52/52; VoiceStateTests 25/25; VoiceTokenTests 59/59; VoiceWebhookTests 57/56; soporte (`ApiFactory` 2/2, `HubProbe` 1/1, `World` 3/3). Total 1129 antes y 1121 después. Las 8 diferencias tienen una sola causa: un `Assert.All(coleccion, x => Assert.Algo(...))` se convierte en un `foreach` con una aserción dentro (una llamada a `Assert` menos por cada `Assert.All`): `InviteTests` 2, `MessageTests` 1, `ModerationTests` 1, `ValidationContractTests` 1, `VoiceReconcileTests` 2 y `VoiceWebhookTests` 1. La comprobación de cada elemento se conserva (se ejecuta una vez por elemento, como antes). Los `Assert.Single` anidados (`LiveKitRealTests`, `ModerationTests`) no cambian el recuento: una `Assert.Equal` + una `Assert.Single` pasan a `HasSingleItem()` + `IsEqualTo`.
- [x] **T-13** Estabilidad y duración (hecha el 2026-12-11 con la decisión del usuario, ver notas).
  - Requisitos: RF-04, RNF-03, RNF-06.
  - Archivos: ninguno (se anota aquí).
  - Dependencias: T-12.
  - Hecho cuando:
    - dos ejecuciones completas más, sin cambios entre ellas, terminan en verde (tres en total con la de T-11), y aquí quedan anotados el total, los errores y la duración de cada una;
    - en una de las tres ejecuciones, el contador temporal de T-07 mide el máximo de fábricas de clase vivas (≤ 4) y el total de `ApiFactory` vivas (máximo posible: 7 en T2, con 4 fixtures más las fábricas propias de `AccountTests`, `HubTests` y `VoiceTokenTests`; 6 en T1 por `ValidationContractTests` y `MessageTests`; 5 en T3 por `AuthTests`; ver plan.md), y se retira después. Si se mide más de 7, se explica qué casos lo causan; (Decisión 2026-12-11: con tandas de 6 los umbrales vigentes son ≤ 6 fábricas de clase y pico total 9 en T1 y T2.)
    - **aviso (sin cambiar umbrales):** el `supervisor` estima que las tandas pueden hacer que la suite supere 1,5 veces la duración de xUnit y activar la «Contingencia». Es una estimación; se decide con la medición real de esta tarea;
    - si la duración media supera 1,5 veces la de T-02, se informa al usuario y se decide aquí la «Contingencia» de plan.md: tandas de 6 o aceptar el intercalado, con su medición de conexiones. Lo decide el usuario y queda anotado;
    - si hay un fallo intermitente, se aplica RNF-03 antes de seguir.
  - Notas (2026-12-11): tres ejecuciones completas seguidas con el mismo código, **435 de 435 en verde, 0 errores, 0 omitidos** cada una, y casos por clase y por método iguales a la línea base en las tres: ejecución 1 (T-11) **1 m 53 s**; ejecución 2 **1 m 49 s**; ejecución 3 (con el contador temporal) **1 m 50 s**. Media **1 m 51 s (111 s)** frente a 1 m 3 s (63 s) de xUnit en T-02: **1,76 veces, por encima del umbral de 1,5**. No se aplica la «Contingencia» (la decide el usuario): queda **pendiente de su decisión** (tandas de 6, aceptar el intercalado o dejarlo así). Ningún fallo intermitente. Contador temporal (ejecución 3; retirado después, `ApiFactory.cs` idéntico al de antes y `TempFactoryCounter.cs` borrado): máximo de fábricas de clase vivas **4** (límite ≤ 4, cumplido); máximo de fábricas por caso vivas a la vez **12**, y máximo total **12**, pero ese pico de 12 se da **en la fase de las 14 clases sin fixture** (sin tandas, con el límite de `ProcessorCount`, 16 aquí): 12 fábricas de casos distintos a la vez (`MetricsTests`, `LogPrivacyTests`, `ForwardedHeadersTests`, `GroupOperationTimeoutTests`, `VoiceRevocationTests`, `RevocationTests`, `TwoInstanceTests`, `HubResilienceTests`, `VoiceWebhookTests`, `ModerationLiveKitFailureTests`, `VoiceReconcileTests` y `LiveKitRealTests`, una cada una) y ninguna fixture de clase. Es el mismo comportamiento que xUnit (una colección por núcleo, cada caso con su fábrica); el plan acotaba el total solo para las fases con tandas. **Durante las tandas el máximo total fue 6** (4 fixtures de clase + `VoiceTokenTests` y `HubTests` con fábrica propia), por debajo de 7.
  - Medición con tandas de 6 (2026-12-11, contingencia 1 elegida por el usuario tras medir 1,76 veces con tandas de 4; 3 tandas: T1 ValidationContractTests, ModerationTests, PermissionTests, MessageTests, AccountTests e InviteTests; T2 HubTests, VoiceTokenTests, AttachmentTests, VoiceStateTests, AvatarTests y AuthTests; T3 ChannelE2eeTests, UnreadTests, IsolationTests, JwtValidationTests, PresenceReaperTests y EndpointMapTests; `TestExecution.cs` con `Tandas.T1` a `T3`): tres ejecuciones completas seguidas con el mismo código, 435 de 435 en verde, 0 errores, 0 omitidos: **1 m 40 s (99,98 s)**, **1 m 41 s (101,34 s)** y **1 m 32 s (91,66 s, con el contador temporal)**. Media **97,7 s**, **1,55 veces** los 63 s de xUnit: **sigue por encima de 1,5 (94,5 s)**. No se aplica la opción 2; T-13 queda abierta y la decisión es del usuario. Dos ejecuciones previas de calibración, con el mismo código, dieron 98 s y 93 s de tiempo de pared (la primera incluye compilación; no se anotó la duración de TUnit): la dispersión entre ejecuciones es de unos 10 s. Contador (ejecución con contador, retirado después): máximo de fábricas de clase vivas **6** (≤ 6, cumplido) en las tres tandas; total de `ApiFactory` vivas durante las tandas: T1 **8** (pico teórico 6 + 3 = 9: `ValidationContractTests`, `MessageTests` y `AccountTests` con fábrica propia; se midieron 2 a la vez), T2 **9** (pico teórico 6 + 3 = 9: `HubTests`, `VoiceTokenTests` y `AuthTests`), T3 **6** (ninguna clase crea fábricas propias). El máximo de 12 sigue dándose solo en la fase de las 14 clases sin fixture.
  - **Decisión (2026-12-11):** con tandas de 4 la media fue 1,76 veces la línea base; el usuario eligió la contingencia 1 (tandas de 6, 3 tandas) y, tras medir 97,7 s (1,55 veces los 63 s de xUnit), la aceptó como diferencia asumida: los 3 s por encima del umbral de 1,5 caben en la dispersión entre ejecuciones (unos 10 s). Rige ahora: tandas de 6, como mucho 6 fábricas de clase vivas y pico total de 9 en T1 y T2 (medido: 8 en T1, 9 en T2, 6 en T3). `node .githooks/scan-leaks.mjs --all`: código de salida 0. T-13 queda marcada como hecha.
- [x] **T-14** Revisión del `supervisor` del incremento 2.
  - Requisitos: RF-01 a RF-07, RF-09, RNF-01 a RNF-05.
  - Archivos: ninguno (revisión).
  - Dependencias: T-05 a T-13.
  - Hecho cuando: el informe es `APROBADO`, tras revisar:
    - la comparación de casos;
    - todas las conversiones de colecciones y de excepciones;
    - al menos un archivo completo por lote frente a la línea base;
    - la ausencia de cambios en `api/src`;
    - RF-09 en el código nuevo (`Support/FixedTime.cs` y `Support/TestExecution.cs`), y que «Deuda de cobertura» esté rellena o diga «ninguno».
  - Notas (2026-12-11): dos rondas. La primera pidió tres cambios, ya corregidos: `IsOfType(typeof(T))` en lugar de `IsTypeOf<T>()` (acepta derivadas) en `HubTests.cs:29`; coherencia de las tandas de 6; y quitar una deuda de cobertura falsa. La segunda dio `APROBADO`: 435 de 435 en verde en 1 m 28 s, build sin advertencias y `scan-leaks` limpio. Dos observaciones menores de la segunda ronda corregidas en las notas de T-09 y T-11.

## 3. Documentación y CI

- [x] **T-15** Comentario de CI.
  - Requisitos: RNF-07.
  - Archivos: `.github/workflows/ci.yml` (`:37`).
  - Dependencias: T-14.
  - Hecho cuando: el comentario del paso de pruebas menciona TUnit sobre Microsoft.Testing.Platform y el `global.json` de la raíz, y los comandos de `:36` y `:38` no cambian.
- [x] **T-16** Documentación.
  - Requisitos: RNF-07.
  - Archivos: `AGENTS.md` (`:85`), `README.md` (`:142-148`).
  - Dependencias: T-14.
  - Hecho cuando: los dos archivos dicen que las pruebas de la API usan TUnit con Microsoft.Testing.Platform (activado por `global.json` en la raíz, así que `dotnet test` se lanza desde el repositorio) y que se filtran con `--treenode-filter "/*/*/<Clase>/*"`. El comando principal sigue siendo `dotnet test api/Nexora.slnx`.
- [x] **T-17** Regla de cobertura mínima en `AGENTS.md`.
  - Requisitos: RF-09, RNF-07.
  - Archivos: `AGENTS.md` (sección «Convenciones»).
  - Dependencias: T-14.
  - Hecho cuando: «Convenciones» tiene un punto breve con las seis categorías de RF-09 (las cinco primeras obligatorias y la sexta según el componente), la aclaración de que las pruebas de integración con `WebApplicationFactory` cuentan, que la categoría 6 se verifica con dobles propios y sin librerías de mocks salvo permiso del usuario, y que se aplica a todo código nuevo o modificado de la API. Lo ejecuta el `implementador`.
- [x] **T-18** Verificación final.
  - Requisitos: RNF-01, RNF-05, RNF-07.
  - Archivos: ninguno.
  - Dependencias: T-15, T-16, T-17.
  - Hecho cuando: build y test en verde; `git diff --stat <ref>` (commit de referencia) dentro de los límites de RNF-01; `node .githooks/scan-leaks.mjs --all` limpio; el estado de este archivo está actualizado.
  - Notas (2026-12-11): `dotnet build api/Nexora.slnx`: 0 advertencias, 0 errores. `dotnet test api/Nexora.slnx --no-build`: 435 de 435 en verde, 0 errores, 0 omitidos, 1 m 26 s. `git diff --stat a108fc7`: sin `api/src`, `api/Dockerfile` ni `dotnet-tools.json`; solo planes, `ci.yml`, `AGENTS.md`, `README.md` y `api/tests` (más `global.json`, `Support/FixedTime.cs`, `Support/TestExecution.cs` y `casos-tunit.txt`, sin seguimiento). `node .githooks/scan-leaks.mjs --all`: código 0.
- [ ] **T-19** Revisión final del `supervisor`.
  - Requisitos: todos.
  - Archivos: ninguno (revisión).
  - Dependencias: T-18.
  - Hecho cuando: el informe es `APROBADO` e incluye la comprobación de RF-09: la regla está en `AGENTS.md` y el código nuevo la cumple. Tras el push del usuario, el job `api` de CI queda en verde (lo confirma el usuario).

## Deuda de cobertura (RF-09)

Huecos evidentes de las categorías de RF-09 en las pruebas existentes, vistos al convertirlas. No se cubren en este plan. Formato: `Clase` · categoría que falta · componente afectado. Lo rellena el `implementador` en el incremento 2.

- Ninguno: al convertir los lotes A a D no se vio ningún hueco evidente de las categorías de RF-09 (la conversión fue mecánica y no incluyó un análisis de cobertura).
  - Nota: la frontera de 100 caracteres de los nombres de servidor y de canal está cubierta por `ValidationContractTests` (incremento 1 del plan 003, «Fronteras del lado válido»: `CreateServer_nombre_en_el_limite`, `RenameServer_nombre_de_100_caracteres`, `CreateChannel_...` y `UpdateChannel_...nombre_de_100_caracteres`), así que la observación anterior de `specs.md` estaba desfasada.

## Trazabilidad requisito a tareas

| Requisito | Tareas |
|---|---|
| RF-01 Ejecución con Microsoft.Testing.Platform | T-05, T-07, T-14 |
| RF-02 Paquetes | T-05, T-11, T-14 |
| RF-03 Fixtures y ciclo de vida | T-06, T-07, T-08, T-09, T-10, T-11 |
| RF-04 Paralelismo y aislamiento | T-03, T-05, T-07, T-08, T-09, T-10, T-11, T-13 |
| RF-05 Conversión de atributos y datos | T-07, T-08, T-09, T-10, T-11 |
| RF-06 Conversión de aserciones | T-06, T-07, T-08, T-09, T-10, T-11 |
| RF-07 Conservación de casos | T-02, T-03, T-04, T-12, T-14 |
| RF-08 Coordinación con el plan 003 | T-01, T-04 (nota ya añadida al redactar el plan) |
| RF-09 Cobertura mínima de pruebas | T-04, T-11, T-14, T-17, T-19 |
| RNF-01 Producción intacta | T-11, T-14, T-18 |
| RNF-02 Dependencias y licencias | T-01, T-05, T-11 |
| RNF-03 Estabilidad | T-13, T-14 |
| RNF-04 Rigor de las aserciones | T-12, T-14 |
| RNF-05 Privacidad y datos | T-03, T-12, T-18 |
| RNF-06 Tiempo de ejecución | T-02, T-13 |
| RNF-07 Documentación y CI | T-15, T-16, T-17, T-18, T-19 |
