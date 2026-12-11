# Pruebas de la API con TUnit: tareas

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [plan.md](plan.md)

Estado: incremento 1 hecho (T-01 a T-03), pendiente de la revisión T-04 del `supervisor`; el resto sin empezar. Commit de referencia (`<ref>`, sustituye a `ddce952`): `build(api): actualizar paquetes e imágenes de .NET a las últimas versiones estables`, pendiente de que lo haga el usuario (hash aún desconocido). Empieza cuando el incremento 1 del plan 003 está aprobado y con commit; al terminar se retoma el plan 003 en su incremento 2. Rutas de pruebas relativas a `api/tests/Nexora.Api.Tests/`. Verificación común **al cerrar cada incremento** (no cada tarea), con Docker en marcha: `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx` en verde, sin cambios en `api/src` (RNF-01). Dentro del incremento 2, el proyecto no compila entre T-05 y T-06: se han quitado los paquetes de xUnit y el soporte aún no se ha convertido. Desde T-06, cada lote termina compilando y en verde sobre lo que ya está convertido. Los mensajes de commit siguen Conventional Commits, no llevan atribución a IA y los ejecuta el usuario.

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
- [x] **T-02** Ejecución de la línea base con xUnit.
  - Requisitos: RF-07, RNF-06.
  - Archivos: ninguno en el repositorio. El TRX va al scratchpad.
  - Dependencias: T-01.
  - Hecho cuando (referencia: 435 casos, según la revisión del incremento 1 del plan 003): `dotnet test api/Nexora.slnx --logger "trx;LogFileName=xunit.trx" --results-directory <scratchpad>/linea-base` termina con 0 errores y 0 omitidos, y aquí quedan anotados el total de casos y la duración. Si algún caso falla, se detiene el plan y se informa: la línea base debe estar en verde.
  - Notas (2026-12-11, repetida tras actualizar los paquetes): línea base con xUnit en `ddce952` más la actualización de paquetes de `api/` y `dotnet-tools.json`, es decir, el contenido del commit de referencia (sin commit al medir; `Microsoft.NET.Test.Sdk` 18.13.0, `xunit.runner.visualstudio` 4.0.2, `coverlet.collector` 10.1.1 y familia .NET 10.0.16): **435 superados, 0 con error, 0 omitidos, total 435**, duración **1 m 3 s** según `dotnet test` (1 m 11 s con compilación, partiendo de `dotnet clean`). El TRX tiene 435 resultados, todos `Passed`, y no se versiona. Una ejecución anterior con los mismos paquetes también dio 435 en verde. Sustituye a la medición con los paquetes antiguos (1 m 14 s; 1 m 26 s con compilación).
- [x] **T-03** Lista normalizada de casos de xUnit.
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
  - Tandas de RF-04 (18 clases con fixture, de mayor a menor duración, de 4 en 4): **T1** ValidationContractTests, ModerationTests, PermissionTests, MessageTests; **T2** AccountTests, InviteTests, HubTests, VoiceTokenTests; **T3** AttachmentTests, VoiceStateTests, AvatarTests, AuthTests; **T4** ChannelE2eeTests, UnreadTests, IsolationTests, JwtValidationTests; **T5** PresenceReaperTests, EndpointMapTests.
- [ ] **T-04** Revisión del `supervisor` del incremento 1.
  - Requisitos: RF-07, RF-08, RF-09.
  - Archivos: ninguno (revisión).
  - Dependencias: T-01 a T-03.
  - Hecho cuando: el informe es `APROBADO` y confirma que `casos-xunit.txt` cuadra con el código (por clase y por método parametrizado) y que en `api/` no hay más cambios que la actualización de paquetes e imágenes del commit de referencia (csproj de la API y de pruebas, `api/Dockerfile`), sin código de pruebas ni de producción. El informe dice cómo queda RF-09; en este incremento no hay código nuevo, así que no aplica.

## 2. Migración a TUnit

- [ ] **T-05** Infraestructura.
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
- [ ] **T-06** Soporte.
  - Requisitos: RF-03, RF-06.
  - Archivos: `Support/ApiFactory.cs`, `Support/World.cs`, `Support/HubProbe.cs`; `Support/FixedTime.cs` (nuevo).
  - Dependencias: T-05.
  - Hecho cuando:
    - `ApiFactory` implementa `IAsyncInitializer` (con `using TUnit.Core.Interfaces;`), con `InitializeAsync` intacto y sin `IAsyncLifetime.DisposeAsync`;
    - las aserciones del soporte usan `await Assert.That`;
    - `AssertNoneAsync` asegura fuera del `lock`;
    - `Support/FixedTime.cs` existe con la firma de plan.md;
    - el proyecto compila con todas las pruebas excluidas.
- [ ] **T-07** Lote A (piloto): `PermissionTests`, `IsolationTests`, `EndpointMapTests` y `AvatarImagesTests`.
  - Requisitos: RF-01, RF-03, RF-04, RF-05, RF-06.
  - Archivos: `PermissionTests.cs`, `IsolationTests.cs`, `EndpointMapTests.cs`, `AvatarImagesTests.cs`; csproj (se quitan sus exclusiones).
  - Dependencias: T-06.
  - Hecho cuando:
    - las cuatro clases compilan y pasan con `dotnet test api/Nexora.slnx`;
    - el número de casos de cada clase coincide con `casos-xunit.txt`;
    - consta en el informe que `dotnet test` falla sin el `global.json` (se ejecuta desde un directorio de trabajo fuera del repositorio) y que una aserción sin `await` da `TUnitAssertions0002` (prueba local, sin dejarla en el código);
    - las clases con fixture del lote llevan su tanda. Un contador temporal en `ApiFactory` (plan.md, «Por qué este paralelismo») muestra que sus fixtures se crean al empezar la tanda y se liberan al terminarla; el resultado queda en el informe y el contador se retira antes de cerrar el lote;
    - si algo contradice el diseño de plan.md, en especial las tandas, se para y se pide la revisión del piloto al `supervisor`. Si hace falta, se consulta al usuario con la «Contingencia».
- [ ] **T-08** Lote B: `AuthTests`, `AccountTests`, `JwtValidationTests`, `AvatarTests`, `InviteTests` y `ValidationContractTests`.
  - Requisitos: RF-03, RF-04, RF-05, RF-06.
  - Archivos: esos seis archivos; csproj (exclusiones).
  - Dependencias: T-07.
  - Hecho cuando: compilan y pasan junto con el lote A; `ValidationContractTests` usa `Support/FixedTime` y ya no tiene `FrozenTime` (`:845`); `CreateInvite_caducidad_en_la_frontera_exacta_con_reloj_fijo` sigue en verde; los casos por clase coinciden con la línea base; `AvatarTests.cs:162` (`byte[]`) usa `IsEquivalentTo(..., CollectionOrdering.Matching)`; `ValidationContractTests` conserva el orden de las tuplas con `CollectionOrdering.Matching` (`ValidationContractTests.cs:61`).
- [ ] **T-09** Lote C: `MessageTests`, `UnreadTests`, `AttachmentTests`, `ChannelE2eeTests`, `HubTests.cs` (3 clases), `HubResilienceTests.cs` (2), `RevocationTests.cs` (3), `ForwardedHeadersTests` y `MetricsTests`.
  - Requisitos: RF-03, RF-04, RF-05, RF-06.
  - Archivos: esos nueve archivos; csproj (exclusiones).
  - Dependencias: T-08.
  - Hecho cuando:
    - compilan y pasan con los lotes anteriores;
    - `ThrowsAsync<HubException>` pasa a `ThrowsExactly<HubException>`;
    - `HubTests.cs` usa `Support/FixedTime` y ya no tiene su `FixedTime` privado (`:307`); `PresenceReaperTests` sigue en verde;
    - `Assert.IsType` pasa a `IsTypeOf`;
    - `Sanear_nombres` (`AttachmentTests.cs:284`) pasa a `async Task` con sus 5 filas, y `Sanear_acota_la_longitud_conservando_la_extension` (`:287`) pasa a `async Task`;
    - `AttachmentTests.cs:73` (`byte[]`) usa `IsEquivalentTo(..., CollectionOrdering.Matching)`, y `ChannelE2eeTests.cs:153` usa `DoesNotContain(...).IgnoringCase()`;
    - los casos por clase coinciden.
- [ ] **T-10** Lote D: `VoiceTokenTests`, `VoiceStateTests`, `VoiceWebhookTests`, `VoiceReconcileTests`, `VoiceRevocationTests`, `ModerationTests.cs` (2 clases) y `LiveKitRealTests`.
  - Requisitos: RF-03, RF-04, RF-05, RF-06.
  - Archivos: esos siete archivos; csproj (exclusiones).
  - Dependencias: T-09.
  - Hecho cuando: `Hierarchy()` es `IEnumerable<Func<(…)>>` con 40 elementos y `[MethodDataSource]`; `ModerationTests.cs:231` usa `DoesNotContain(...).IgnoringCase()`; los `Assert.Single` anidados de `LiveKitRealTests.cs:135,201-226` se sacan a una variable; los dos casos de `LiveKitRealTests` pasan con LiveKit real; los casos por clase coinciden.
- [ ] **T-11** Cierre de la conversión.
  - Requisitos: RF-02, RF-03, RF-04, RF-05, RF-06, RNF-01, RNF-02.
  - Archivos: csproj (sin el `ItemGroup` temporal).
  - Dependencias: T-10.
  - Hecho cuando:
    - el `grep` de restos de xUnit y de `Compile Remove` de plan.md («Verificación») no devuelve nada;
    - el número de `[NotInParallel(nameof(` es igual al de clases con `[Test]`;
    - las 18 clases con fixture tienen su `[ParallelGroup(Tandas.Tn)]`, ninguna tanda pasa de 4 clases, ninguna clase sin fixture tiene tanda y no queda el contador temporal;
    - no hay supresiones de analizadores nuevas;
    - `dotnet list ... package --include-transitive` no muestra `CodeCoverage`, `Telemetry` ni `ApplicationInsights`;
    - build sin advertencias y suite completa en verde;
    - `git diff --stat <ref>` (commit de referencia) sin `api/src`;
    - los huecos evidentes de RF-09 vistos al convertir (lotes A a D) quedan en «Deuda de cobertura», sin cubrirlos.
- [ ] **T-12** Comparación de casos y de aserciones.
  - Requisitos: RF-07, RNF-04, RNF-05.
  - Archivos: `.claude/plans/004-tunit-pruebas-api/casos-tunit.txt` (nuevo).
  - Dependencias: T-11.
  - Hecho cuando:
    - `casos-tunit.txt` tiene el mismo total y los mismos casos por método que `casos-xunit.txt`, y las líneas con argumentos coinciden tras normalizar (las diferencias solo de formato se listan en el informe);
    - el informe incluye una tabla por archivo con las aserciones antes (`Assert.`, en el commit de referencia) y después (`Assert.That(`), y explica cada diferencia;
    - todas las llamadas a `IsEquivalentTo(` llevan `CollectionOrdering.Matching`.
- [ ] **T-13** Estabilidad y duración.
  - Requisitos: RF-04, RNF-03, RNF-06.
  - Archivos: ninguno (se anota aquí).
  - Dependencias: T-12.
  - Hecho cuando:
    - dos ejecuciones completas más, sin cambios entre ellas, terminan en verde (tres en total con la de T-11), y aquí quedan anotados el total, los errores y la duración de cada una;
    - en una de las tres ejecuciones, el contador temporal de T-07 mide el máximo de fábricas de clase vivas (≤ 4) y el total de `ApiFactory` vivas (máximo posible: 7 en T2, con 4 fixtures más las fábricas propias de `AccountTests`, `HubTests` y `VoiceTokenTests`; 6 en T1 por `ValidationContractTests` y `MessageTests`; 5 en T3 por `AuthTests`; ver plan.md), y se retira después. Si se mide más de 7, se explica qué casos lo causan;
    - **aviso (sin cambiar umbrales):** el `supervisor` estima que las tandas pueden hacer que la suite supere 1,5 veces la duración de xUnit y activar la «Contingencia». Es una estimación; se decide con la medición real de esta tarea;
    - si la duración media supera 1,5 veces la de T-02, se informa al usuario y se decide aquí la «Contingencia» de plan.md: tandas de 6 o aceptar el intercalado, con su medición de conexiones. Lo decide el usuario y queda anotado;
    - si hay un fallo intermitente, se aplica RNF-03 antes de seguir.
- [ ] **T-14** Revisión del `supervisor` del incremento 2.
  - Requisitos: RF-01 a RF-07, RF-09, RNF-01 a RNF-05.
  - Archivos: ninguno (revisión).
  - Dependencias: T-05 a T-13.
  - Hecho cuando: el informe es `APROBADO`, tras revisar:
    - la comparación de casos;
    - todas las conversiones de colecciones y de excepciones;
    - al menos un archivo completo por lote frente a la línea base;
    - la ausencia de cambios en `api/src`;
    - RF-09 en el código nuevo (`Support/FixedTime.cs` y `Support/TestExecution.cs`), y que «Deuda de cobertura» esté rellena o diga «ninguno».

## 3. Documentación y CI

- [ ] **T-15** Comentario de CI.
  - Requisitos: RNF-07.
  - Archivos: `.github/workflows/ci.yml` (`:37`).
  - Dependencias: T-14.
  - Hecho cuando: el comentario del paso de pruebas menciona TUnit sobre Microsoft.Testing.Platform y el `global.json` de la raíz, y los comandos de `:36` y `:38` no cambian.
- [ ] **T-16** Documentación.
  - Requisitos: RNF-07.
  - Archivos: `AGENTS.md` (`:85`), `README.md` (`:142-148`).
  - Dependencias: T-14.
  - Hecho cuando: los dos archivos dicen que las pruebas de la API usan TUnit con Microsoft.Testing.Platform (activado por `global.json` en la raíz, así que `dotnet test` se lanza desde el repositorio) y que se filtran con `--treenode-filter "/*/*/<Clase>/*"`. El comando principal sigue siendo `dotnet test api/Nexora.slnx`.
- [ ] **T-17** Regla de cobertura mínima en `AGENTS.md`.
  - Requisitos: RF-09, RNF-07.
  - Archivos: `AGENTS.md` (sección «Convenciones»).
  - Dependencias: T-14.
  - Hecho cuando: «Convenciones» tiene un punto breve con las seis categorías de RF-09 (las cinco primeras obligatorias y la sexta según el componente), la aclaración de que las pruebas de integración con `WebApplicationFactory` cuentan, que la categoría 6 se verifica con dobles propios y sin librerías de mocks salvo permiso del usuario, y que se aplica a todo código nuevo o modificado de la API. Lo ejecuta el `implementador`.
- [ ] **T-18** Verificación final.
  - Requisitos: RNF-01, RNF-05, RNF-07.
  - Archivos: ninguno.
  - Dependencias: T-15, T-16, T-17.
  - Hecho cuando: build y test en verde; `git diff --stat <ref>` (commit de referencia) dentro de los límites de RNF-01; `node .githooks/scan-leaks.mjs --all` limpio; el estado de este archivo está actualizado.
- [ ] **T-19** Revisión final del `supervisor`.
  - Requisitos: todos.
  - Archivos: ninguno (revisión).
  - Dependencias: T-18.
  - Hecho cuando: el informe es `APROBADO` e incluye la comprobación de RF-09: la regla está en `AGENTS.md` y el código nuevo la cumple. Tras el push del usuario, el job `api` de CI queda en verde (lo confirma el usuario).

## Deuda de cobertura (RF-09)

Huecos evidentes de las categorías de RF-09 en las pruebas existentes, vistos al convertirlas. No se cubren en este plan. Formato: `Clase` · categoría que falta · componente afectado. Lo rellena el `implementador` en el incremento 2.

- (vacío hasta el incremento 2)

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
