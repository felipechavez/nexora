# Pruebas de la API con TUnit: tareas

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [plan.md](plan.md)

Estado: plan redactado y pendiente de aprobación; ninguna tarea empezada. Empieza cuando el incremento 1 del plan 003 está aprobado y con commit; al terminar se retoma el plan 003 en su incremento 2. Rutas de pruebas relativas a `api/tests/Nexora.Api.Tests/`. Verificación común **al cerrar cada incremento** (no cada tarea), con Docker en marcha: `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx` en verde, sin cambios en `api/src` (RNF-01). Dentro del incremento 2, el proyecto no compila entre T-05 y T-06: se han quitado los paquetes de xUnit y el soporte aún no se ha convertido. Desde T-06, cada lote termina compilando y en verde sobre lo que ya está convertido. Los mensajes de commit siguen Conventional Commits, no llevan atribución a IA y los ejecuta el usuario.

## 1. Línea base (sin cambios en `api/`)

- [ ] **T-01** Precondiciones y versiones.
  - Requisitos: RF-08, RNF-02.
  - Archivos: ninguno (comprobación). La versión elegida se anota en esta tarea.
  - Dependencias: T-03 del plan 003 aprobada por el `supervisor` y con commit del usuario.
  - Hecho cuando:
    - `git status` no muestra cambios en `api/` ni en `.github/`;
    - nuget.org confirma la última versión estable 1.x de `TUnit.Engine` y `TUnit.Assertions` (1.90.6 al redactar), con licencia MIT y dependencias transitivas MIT en `net10.0`;
    - la versión queda anotada aquí. Si es posterior a 1.90.6, se indica qué cambia según sus notas de versión.
- [ ] **T-02** Ejecución de la línea base con xUnit.
  - Requisitos: RF-07, RNF-06.
  - Archivos: ninguno en el repositorio. El TRX va al scratchpad.
  - Dependencias: T-01.
  - Hecho cuando (referencia: 435 casos, según la revisión del incremento 1 del plan 003): `dotnet test api/Nexora.slnx --logger "trx;LogFileName=xunit.trx" --results-directory <scratchpad>/linea-base` termina con 0 errores y 0 omitidos, y aquí quedan anotados el total de casos y la duración. Si algún caso falla, se detiene el plan y se informa: la línea base debe estar en verde.
- [ ] **T-03** Lista normalizada de casos de xUnit.
  - Requisitos: RF-07, RNF-05.
  - Archivos: `.claude/plans/004-tunit-pruebas-api/casos-xunit.txt` (nuevo).
  - Dependencias: T-02.
  - Hecho cuando:
    - el archivo sigue el formato de RF-07: una línea por caso, ordenada, con el resumen por clase al final y sin nombres de equipo, de usuario ni rutas;
    - el total coincide con el recuento estático (`[Fact]` + filas de `[InlineData]` + 40 de `Hierarchy()`);
    - el script de normalización se queda en el scratchpad;
    - aquí quedan anotadas la duración por clase del TRX y la composición de las tandas de RF-04: las 18 clases con fixture ordenadas por duración, de mayor a menor, y agrupadas de 4 en 4.
- [ ] **T-04** Revisión del `supervisor` del incremento 1.
  - Requisitos: RF-07, RF-08.
  - Archivos: ninguno (revisión).
  - Dependencias: T-01 a T-03.
  - Hecho cuando: el informe es `APROBADO` y confirma que `casos-xunit.txt` cuadra con el código (por clase y por método parametrizado) y que no hay cambios en `api/`.

## 2. Migración a TUnit

- [ ] **T-05** Infraestructura.
  - Requisitos: RF-01, RF-02, RF-04, RNF-02.
  - Archivos: `global.json` (nuevo, en la raíz); `Nexora.Api.Tests.csproj`; `Support/TestExecution.cs` (nuevo).
  - Dependencias: T-04.
  - Hecho cuando:
    - el `global.json` es el de plan.md;
    - el csproj tiene los seis paquetes de plan.md con la versión de T-01, sin `<Using Include="Xunit" />`, y lleva un `ItemGroup` temporal con `<Compile Remove>` para cada archivo `*Tests.cs`;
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
    - `git diff --stat` sin `api/src`.
- [ ] **T-12** Comparación de casos y de aserciones.
  - Requisitos: RF-07, RNF-04, RNF-05.
  - Archivos: `.claude/plans/004-tunit-pruebas-api/casos-tunit.txt` (nuevo).
  - Dependencias: T-11.
  - Hecho cuando:
    - `casos-tunit.txt` tiene el mismo total y los mismos casos por método que `casos-xunit.txt`, y las líneas con argumentos coinciden tras normalizar (las diferencias solo de formato se listan en el informe);
    - el informe incluye una tabla por archivo con las aserciones antes (`Assert.`, en el commit base) y después (`Assert.That(`), y explica cada diferencia;
    - todas las llamadas a `IsEquivalentTo(` llevan `CollectionOrdering.Matching`.
- [ ] **T-13** Estabilidad y duración.
  - Requisitos: RF-04, RNF-03, RNF-06.
  - Archivos: ninguno (se anota aquí).
  - Dependencias: T-12.
  - Hecho cuando:
    - dos ejecuciones completas más, sin cambios entre ellas, terminan en verde (tres en total con la de T-11), y aquí quedan anotados el total, los errores y la duración de cada una;
    - en una de las tres ejecuciones, el contador temporal de T-07 mide el máximo de fábricas de clase vivas (≤ 4) y el total de `ApiFactory` vivas (pico esperado: 5 en la tanda de `ValidationContractTests`), y se retira después;
    - si la duración media supera 1,5 veces la de T-02, se informa al usuario y se decide aquí la «Contingencia» de plan.md: tandas de 6 o aceptar el intercalado, con su medición de conexiones. Lo decide el usuario y queda anotado;
    - si hay un fallo intermitente, se aplica RNF-03 antes de seguir.
- [ ] **T-14** Revisión del `supervisor` del incremento 2.
  - Requisitos: RF-01 a RF-07, RNF-01 a RNF-05.
  - Archivos: ninguno (revisión).
  - Dependencias: T-05 a T-13.
  - Hecho cuando: el informe es `APROBADO`, tras revisar:
    - la comparación de casos;
    - todas las conversiones de colecciones y de excepciones;
    - al menos un archivo completo por lote frente a la línea base;
    - la ausencia de cambios en `api/src`.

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
- [ ] **T-17** Verificación final.
  - Requisitos: RNF-01, RNF-05, RNF-07.
  - Archivos: ninguno.
  - Dependencias: T-15, T-16.
  - Hecho cuando: build y test en verde; `git diff --stat` del plan completo dentro de los límites de RNF-01; `node .githooks/scan-leaks.mjs --all` limpio; el estado de este archivo está actualizado.
- [ ] **T-18** Revisión final del `supervisor`.
  - Requisitos: todos.
  - Archivos: ninguno (revisión).
  - Dependencias: T-17.
  - Hecho cuando: el informe es `APROBADO`. Tras el push del usuario, el job `api` de CI queda en verde (lo confirma el usuario).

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
| RNF-01 Producción intacta | T-11, T-14, T-17 |
| RNF-02 Dependencias y licencias | T-01, T-05, T-11 |
| RNF-03 Estabilidad | T-13, T-14 |
| RNF-04 Rigor de las aserciones | T-12, T-14 |
| RNF-05 Privacidad y datos | T-03, T-12, T-17 |
| RNF-06 Tiempo de ejecución | T-02, T-13 |
| RNF-07 Documentación y CI | T-15, T-16, T-17, T-18 |
