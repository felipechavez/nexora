# Pruebas de la API con TUnit: plan técnico

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [tasks.md](tasks.md)

Las rutas de pruebas son relativas a `api/tests/Nexora.Api.Tests/` salvo que se indique otra cosa.

## Hechos del código que condicionan el diseño

- **Un solo proyecto de pruebas .NET** en la solución (`api/Nexora.slnx:5-7`).
  - `Nexora.Api.Tests.csproj:4-8`: `net10.0`, `Nullable`, `ImplicitUsings` y `TreatWarningsAsErrors=true`.
  - Paquetes en `:12-19`, en el commit de referencia (ver «Commit de referencia» abajo): `coverlet.collector` 10.1.1, `Microsoft.NET.Test.Sdk` 18.13.0, `xunit` 2.9.3 y `xunit.runner.visualstudio` 4.0.2, que salen; y los cuatro que se quedan: `Microsoft.AspNetCore.Mvc.Testing` 10.0.16, `Microsoft.AspNetCore.SignalR.Client` 10.0.16, `Testcontainers.PostgreSql` 4.17.0 y `Testcontainers.Redis` 4.17.0.
  - `<Using Include="Xunit" />` en `:23`.
  - No hay `global.json`, `Directory.Build.*`, `*.runsettings` ni `xunit.runner.json` en el repositorio. xUnit corre, por tanto, con su configuración por defecto: cada clase es una colección, las colecciones corren en paralelo hasta tantas como núcleos lógicos y los casos de una clase van en serie.
- **32 clases de prueba en 26 archivos**, contando `ValidationContractTests` en su estado actual:
  - **Con `IClassFixture<ApiFactory>` (18):** `AccountTests`, `AttachmentTests`, `AuthTests`, `AvatarTests`, `ChannelE2eeTests`, `EndpointMapTests`, `HubTests`, `PresenceReaperTests` (`HubTests.cs:281`), `InviteTests`, `IsolationTests`, `JwtValidationTests`, `MessageTests`, `ModerationTests`, `PermissionTests`, `UnreadTests`, `ValidationContractTests`, `VoiceStateTests` y `VoiceTokenTests`.
  - **Sin fixture (14),** que crean una `ApiFactory` por caso con `new ApiFactory()` + `InitializeAsync()` y `await using`: `AvatarImagesTests`, `ForwardedHeadersTests`, `HubResilienceTests`, `TwoInstanceTests` (`HubResilienceTests.cs:217`), `LogPrivacyTests` (`HubTests.cs:260`), `LiveKitRealTests`, `MetricsTests`, `ModerationLiveKitFailureTests` (`ModerationTests.cs:442`), `RevocationTests`, `GroupOperationTimeoutTests` (`RevocationTests.cs:196`), `RequestLogPrivacyTests` (`RevocationTests.cs:288`), `VoiceReconcileTests`, `VoiceRevocationTests` y `VoiceWebhookTests`.
  - No hay `ICollectionFixture`, `[Collection]`, `ITestOutputHelper`, `Skip`, `Trait`, `Timeout` ni atributos de ensamblado (`grep`).
- **Recuento estático** (la cifra real la fijan la línea base, T-02 y T-03):
  - En `9d5cc03`: 226 `[Fact]` y 15 `[Theory]` (241 métodos), con 50 filas de `[InlineData]` y un `[MemberData]` de 40 elementos (`ModerationTests.cs:48-62,64`): 226 + 50 + 40 = 316 casos.
  - Línea base del incremento 1 del plan 003 (aprobada): **435 casos** = 316 + 119 de las pruebas nuevas. No se fija aquí cómo se reparten los 119; lo detallan T-02 y T-03.
- **`ApiFactory`** (`Support/ApiFactory.cs:33-141`):
  - Implementa `IAsyncLifetime`. `InitializeAsync` (`:58-77`) pide una base de datos nueva a `SharedPostgres`, un prefijo de Redis propio (`:68`) y un bucket propio (`:76`).
  - `DisposeAsync` de `IAsyncLifetime` no hace nada (`:79`). Hoy libera el host el `Dispose` de `WebApplicationFactory`, que xUnit llama al terminar la clase.
  - Muchas pruebas usan `InitializeAsync()` directamente sobre fábricas propias, por ejemplo `HubResilienceTests.cs:36-42`, `MetricsTests.cs:17-24` y `LiveKitRealTests.cs:43-44`.
  - `Program` es público (`api/src/Nexora.Api/Program.cs:308`), y el punto de entrada que genera Microsoft.Testing.Platform se llama `MicrosoftTestingPlatformEntryPoint`. No hay choque de nombres con `WebApplicationFactory<Program>`.
- **Contenedores compartidos por proceso**, con `Lazy<Task<…>>` estáticos:
  - PostgreSQL con `max_connections=400` (`Support/SharedPostgres.cs:9-17`) y `MaxPoolSize = 8` por fábrica (`:35`). Hay un comentario sobre «too many clients» con decenas de fábricas (`:12-13`).
  - Redis (`Support/SharedServices.cs:11-16`) y MinIO (`:31-44`).
- **Estado compartido dentro de una clase con fixture.** Las pruebas de una misma clase comparten fábrica, y algunas dependen de que ningún otro caso de la clase la use a la vez:
  - `ModerationTests` cuenta llamadas en el `FakeLiveKitRooms` compartido de la fábrica (`ModerationTests.cs:16`; p. ej. `:79-80`, `:142-143` y `:274`). Un caso simultáneo de la misma clase sumaría sus llamadas.
  - `AccountTests.cs:485-510` ejecuta `GroupReconciliationService.RunOnceAsync` sobre toda la base de datos de la clase, así que actuaría también sobre las conexiones y usuarios de otros casos en marcha.
  - Varias clases leen `factory.Logs` completos para comprobar que no hay PII (p. ej. `AccountTests.cs:453`). Con casos simultáneos, se mezclarían los logs de otros casos.

  Por eso hay que conservar la ejecución en serie dentro de cada clase.
- **`LiveKitRealTests`** (2 casos) levanta LiveKit y el CLI en contenedores y llama a `TestcontainersSettings.ExposeHostPortsAsync` (`LiveKitRealTests.cs:60`), que es global al proceso. Hoy sus dos casos van en serie.
- **Construcciones de xUnit que exigen algo más que sustituir texto:**
  - Comparaciones de secuencias con `Assert.Equal`, con el orden como parte del contrato. Por ejemplo, `EndpointMapTests.cs:102-104`, `MessageTests.cs:53-61,163,168`, `ModerationTests.cs:201,285,297-300,413-416`, `VoiceStateTests.cs:22-24`, `VoiceReconcileTests.cs:73,116`, `VoiceRevocationTests.cs:78`, `ChannelE2eeTests.cs:160`, `LiveKitRealTests.cs:199,209,224` y `ValidationContractTests.cs:61`.
  - Excepciones: `Assert.ThrowsAsync<HubException>` en `HubTests.cs:196-199` y `HubResilienceTests.cs:207`; `ThrowsAny`/`ThrowsAnyAsync` en `AuthTests.cs:290`, `ForwardedHeadersTests.cs:111`, `MetricsTests.cs:71` (lee la excepción) y `RevocationTests.cs:192`.
  - `Assert.IsType` en `HubTests.cs:26`.
  - `Assert.InRange` en `AvatarTests.cs:156-157` y `VoiceTokenTests.cs:39`.
  - `Assert.All` en `InviteTests.cs:112,162`, `MessageTests.cs:265`, `ModerationTests.cs:417`, `VoiceReconcileTests.cs:123,130` y `VoiceWebhookTests.cs:157`.
  - `Assert.Single` con predicado o anidado en `AccountTests.cs:374`, `LiveKitRealTests.cs:135-226` y `RevocationTests.cs:316,323`.
  - Una aserción dentro de un `lock` (`Support/HubProbe.cs:89-90`).
  - Un helper síncrono de aserción (`PermissionTests.cs:11-12`).
  - Métodos de prueba `void`: `AttachmentTests.cs:284` (`Sanear_nombres`) y `:287` (`Sanear_acota_la_longitud_conservando_la_extension`), y `EndpointMapTests.cs:99`.
  - `Assert.Equal` con `byte[]` en `AttachmentTests.cs:73` y `AvatarTests.cs:162`.
  - `Assert.DoesNotContain(sub, s, StringComparison.OrdinalIgnoreCase)` en `ChannelE2eeTests.cs:153` y `ModerationTests.cs:231`.
  - `Assert.Equal(x, Assert.Single(...).Prop)` anidado en `LiveKitRealTests.cs:135` (y `Assert.True(Assert.Single(...).Prop)` en `:201-226`).
  - Aserciones en el soporte: `Support/ApiFactory.cs:122,131` y `Support/World.cs:36,53,60`.
- **Recuento de aserciones** (`grep -o "Assert\.[A-Za-z]*"`, sin `ValidationContractTests`): unas 1.100. 750 son `Assert.Equal`, 89 `True`, 51 `False`, 42 `DoesNotContain`, 32 `Null`, 26 `Single`, 25 `Empty` y 21 `Contains`; el resto, menos de 10 por tipo.
- **Nadie usa la cobertura.** `coverlet.collector` está en el csproj, pero ni `ci.yml`, ni el README ni AGENTS.md la mencionan (`grep` de `coverlet`, `coverage` y `cobertura`). No hace falta sustituto.
- **Comandos documentados:**
  - `AGENTS.md:85` y `README.md:142-148` usan `dotnet test api/Nexora.slnx`.
  - `.github/workflows/ci.yml:36-38` ejecuta `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx --no-build` en `ubuntu-latest` con `setup-dotnet` `10.0.x`, sin `global-json-file`.
  - `api/Dockerfile` usa como contexto `api/` y no copia las pruebas (`api/.dockerignore:3`), así que el `global.json` de la raíz no le afecta.
- **TestResults** está en `.gitignore:29`.
- **Commit de referencia.** A petición del usuario («actualicemos toda la linea base y paquetes a lo mas actual»), la línea base se repitió con los paquetes y las imágenes de .NET actualizados. Ese cambio lo confirma el usuario en el commit `build(api): actualizar paquetes e imágenes de .NET a las últimas versiones estables` (`a108fc7`; aquí se escribe `<ref>`), que sustituye a `ddce952` como referencia de la línea base y de «producción intacta». Contenido (verificado con `git diff` antes del commit):
  - `api/src/Nexora.Api/Nexora.Api.csproj:12-22`: `AWSSDK.S3` 4.1.4.3, `Microsoft.AspNetCore.*` y `Microsoft.EntityFrameworkCore.Design` 10.0.16 y `Microsoft.Bcl.Cryptography` 10.0.16 (nuevo);
  - `Nexora.Api.Tests.csproj:12-19`: los valores de arriba;
  - `dotnet-tools.json`: `dotnet-ef` 10.0.16;
  - `api/Dockerfile`: SDK 10.0.405 y aspnet 10.0.16;
  - con xUnit: 435 de 435 en verde y la misma lista de casos (tasks.md, T-02 y T-03).

  Este plan no cambia ninguna de esas versiones: T-05 solo quita los cuatro paquetes de xUnit y añade los dos de TUnit.

## Hechos de TUnit y de la plataforma (comprobados al redactar)

Fuentes: los `.nuspec` y el contenido de los paquetes en nuget.org, y un proyecto desechable en el scratchpad (fuera del repositorio) con el SDK 10.0.403 local. Ese proyecto tenía `net10.0`, `Nullable` y `TreatWarningsAsErrors`, como el real.

- **Versión:** se usa TUnit **1.91.0** (publicada el 2026-12-10, la última estable; la eligió el usuario en T-01). Los experimentos de este documento (spikes del `planificador` y del `supervisor`, proyectos desechables) se hicieron con la 1.90.6; el piloto T-07 valida la 1.91.0 y, si algo difiere, se para y se avisa. Las notas de versión de la 1.91.0 sobre la 1.90.6 no traen cambios incompatibles con este plan (ver tasks.md, T-01). `TUnit`, `TUnit.Core`, `TUnit.Engine` y `TUnit.Assertions` (1.90.6 y 1.91.0) llevan licencia MIT. TUnit publica versiones con mucha frecuencia, así que se fija la versión exacta.
- **Dependencias:**
  - `TUnit.Engine` 1.90.6 y 1.91.0 (`net10.0`) dependen de `TUnit.Core`, `Microsoft.Testing.Platform` 2.5.3, `Microsoft.Testing.Platform.MSBuild` 2.5.3 y `Microsoft.Testing.Extensions.TrxReport.Abstractions` 2.5.3, todas MIT.
  - El metapaquete `TUnit` añade `Microsoft.Testing.Extensions.CodeCoverage` 18.12.0 (licencia de archivo «Microsoft .NET Library», propietaria), `Microsoft.Testing.Extensions.Telemetry` 2.5.3 (MIT, con `Microsoft.ApplicationInsights`; se desactiva con `TESTINGPLATFORM_TELEMETRY_OPTOUT` o `DOTNET_CLI_TELEMETRY_OPTOUT`) y `Microsoft.Testing.Extensions.TrxReport` 2.5.3.
  - Con solo `TUnit.Engine` y `TUnit.Assertions`, el proyecto compila y se ejecuta, y en `bin/` no aparecen ensamblados de telemetría ni de cobertura.
- **Propiedades que fija `TUnit.Engine`** (`buildTransitive/net10.0/TUnit.Engine.props`): `OutputType=Exe`, `IsTestProject`, `IsTestingPlatformApplication`, `TestingPlatformDotnetTestSupport`, `GenerateProgramFile=false` y `LangVersion=latest` si no hay otra. No hace falta declararlas.
- **`dotnet test` en .NET 10:**
  - Sin el runner en `global.json`, el destino VSTest de `Microsoft.Testing.Platform.MSBuild` 2.5.3 falla con «Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK and later» (`Microsoft.Testing.Platform.MSBuild.targets:395`; reproducido).
  - Con `{ "test": { "runner": "Microsoft.Testing.Platform" } }` en un directorio padre del de trabajo, `dotnet test <ruta>/<solución>.slnx` (argumento posicional) y `--no-build` funcionan.
  - El `global.json` se busca desde el directorio de trabajo, no desde la solución: ejecutado desde fuera, falla.
- **xUnit 2 y TUnit no pueden convivir** en una ejecución de `dotnet test` en .NET 10:
  - En modo Microsoft.Testing.Platform, xUnit 2 no tiene adaptador y sus pruebas no se ejecutan, sin dar error.
  - En modo VSTest, el proyecto de TUnit hace fallar la ejecución.

  Por eso la migración es de un solo paso en cuanto a la ejecución.
- **Comprobado en el proyecto desechable:**
  - La inyección por constructor primario necesita `[ClassDataSource<T>(Shared = SharedType.PerClass)]` en la clase. Sin él, da el error `TUnit0038`.
  - `IAsyncInitializer` se ejecuta antes del primer caso, y TUnit no lee las propiedades públicas de la instancia: ni una de tipo `IDisposable` ni una `IServiceProvider` se tocaron. Es lo que importa para `WebApplicationFactory.Server`, que arranca el host al leerse.
  - `[NotInParallel("<clave>")]` en la clase hace que sus casos no se solapen.
  - `[assembly: ParallelLimiter<T>]`, con `T : IParallelLimit` y `Limit = Environment.ProcessorCount`, compila y convive con el anterior.
  - `[Arguments]` con enums y `HttpStatusCode`, y `[MethodDataSource]` con `IEnumerable<Func<(string, Who, HttpStatusCode)>>`, se expanden en un caso por fila.
  - Todas las aserciones de RF-06 compilan y pasan, incluidas `HasSingleItem()` (devuelve el elemento), `IsBetween`, `IsOfType(typeof(T))`, `ThrowsExactly<T>`, `Throws<T>` (devuelve `T?`) e `IsEquivalentTo(..., CollectionOrdering.Matching)`.
  - Una aserción sin `await` da error (`TUnitAssertions0002` y `CS4014`), y `Assert.That(<constante>)` también (`TUnitAssertions0005`).
  - `Assert.That(bytes).IsEqualTo(otrosBytes)` con dos `byte[]` iguales **falla**, porque compara por referencia. `IsEquivalentTo(..., CollectionOrdering.Matching)` pasa con el mismo contenido y falla si cambia el orden. `DoesNotContain(sub).IgnoringCase()` y `Contains(sub).IgnoringCase()` existen y se comportan como `StringComparison.OrdinalIgnoreCase`.
- **Vida de las fixtures `PerClass` (medido).** El `supervisor` midió con TUnit 1.90.6 (medición anterior a la elección de la 1.91.0) que, con `ClassDataSource PerClass` y `[NotInParallel(nameof(<Clase>))]`, TUnit intercala las clases (primero el caso 1 de cada una, luego el 2…), inicializa pronto las fixtures de todas y libera casi todas al final. Con `ParallelLimiter`=1 llegó a tener 5 de 6 fixtures vivas a la vez. Lo reproduje en un segundo proyecto desechable: 6 clases × 3 casos con una fixture que cuenta las instancias vivas.
  - Con `[NotInParallel]` por clase y límite 2, máximo de fixtures vivas = 6 de 6. Con límite 1, también 6. **Bajar el límite no acota las fábricas vivas.**
  - Con `[ParallelGroup("<tanda>")]` en grupos de 2 clases, máximo = 2. TUnit ejecuta las tandas una tras otra. Dentro de una tanda, las clases corren en paralelo y cada una en serie. Las fixtures de una tanda se inicializan al empezarla y se liberan al terminarla, antes de inicializar las de la siguiente.
  - Las clases sin `[ParallelGroup]` se ejecutan en una fase propia, sin solaparse con las tandas (en la prueba, antes de ellas), respetando el `ParallelLimiter`.
  - En las dos variantes, los casos de una clase se ejecutan en orden distinto al de declaración (p. ej. `T2`, `T1`, `T0`).
- **Ejecución por defecto de TUnit:** todo en paralelo, con un máximo de 2 × núcleos (`--maximum-parallel-tests` o `TUNIT_MAX_PARALLEL_TESTS`) y sin tiempo límite por caso.
- **Informes:** sin opciones, TUnit escribe `TestResults/<ensamblado>-<so>-net10.0-report.html` y `.tunit-report.json` en el directorio de resultados. El JSON trae `className` (con los parámetros del constructor, p. ej. `ClassB(Fixture)`), `displayName` (`Metodo(Owner, OK)`, sin comillas) y `status`. También trae `machineName` y rutas locales: no se versiona.
- **Filtros:** `--filter` de VSTest no existe. Se usa `--treenode-filter "/*/*/<Clase>/*"` (comprobado).
- **Corrector automático:** `TUnit.Core` incluye `TUXU0001` («xUnit code can be converted to TUnit code»). No se usa (decisión por defecto 8).

## Diseño común

### `global.json` (raíz)

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

Sin sección `sdk`: este plan no fija el SDK.

### csproj de pruebas

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" Version="10.0.16" />
  <PackageReference Include="Microsoft.AspNetCore.SignalR.Client" Version="10.0.16" />
  <PackageReference Include="Testcontainers.PostgreSql" Version="4.17.0" />
  <PackageReference Include="Testcontainers.Redis" Version="4.17.0" />
  <PackageReference Include="TUnit.Assertions" Version="1.91.0" />
  <PackageReference Include="TUnit.Engine" Version="1.91.0" />
</ItemGroup>
```

Los cuatro paquetes que se quedan conservan exactamente la versión del commit de referencia (10.0.16 y 4.17.0); si al implementar el csproj tiene una versión mayor, se mantiene la mayor y no se baja ninguna. Se elimina el `ItemGroup` de `<Using Include="Xunit" />`. TUnit aporta sus propios usings implícitos (`TUnit.Core` y las aserciones); se comprobó que `Assert.That` resuelve sin `using`.

### Soporte

- `Support/ApiFactory.cs`:
  - `IAsyncLifetime` pasa a `IAsyncInitializer`, con `using TUnit.Core.Interfaces;`, porque esa interfaz no está en los usings implícitos y sin el `using` da CS0246. `public async Task InitializeAsync()` no cambia.
  - Se elimina `Task IAsyncLifetime.DisposeAsync()`.
  - Se convierten las aserciones de `CreateUserAsync` y `LoginAsync`.
- `Support/World.cs`: se convierten tres aserciones.
- `Support/FixedTime.cs` (nuevo): `public sealed class FixedTime(DateTimeOffset now) : TimeProvider` con `GetUtcNow() => now`. Sustituye a los relojes privados duplicados `FixedTime` (`HubTests.cs:307`, usado en `:290`) y `FrozenTime` (`ValidationContractTests.cs:845`, usado en `:860`), que son idénticos. El comportamiento no cambia.
- `Support/HubProbe.cs`: `AssertNoneAsync` copia `_received` dentro del `lock` y aplica `await Assert.That(copia).DoesNotContain(...)` fuera.
- `Support/TestExecution.cs` (nuevo):

  ```csharp
  [assembly: ParallelLimiter<Nexora.Api.Tests.Support.ProcessorCountLimit>]

  namespace Nexora.Api.Tests.Support;

  /// <summary>Tantas pruebas a la vez como núcleos: el maxParallelThreads por defecto de xUnit 2.</summary>
  public sealed class ProcessorCountLimit : TUnit.Core.Interfaces.IParallelLimit
  {
      public int Limit { get; } = Environment.ProcessorCount;
  }

  /// <summary>Tandas de clases con ApiFactory propia: como mucho 6 fábricas de clase vivas a la vez.</summary>
  public static class Tandas
  {
      public const string T1 = "tanda-1";
      public const string T2 = "tanda-2";
      public const string T3 = "tanda-3";
  }
  ```

  La composición de las tandas sale de la línea base (ver «Por qué este paralelismo»).
- `FakeLiveKitRooms.cs`, `Interceptors.cs`, `MembershipFault.cs`, `SharedPostgres.cs`, `SharedServices.cs` y `VoiceTestKit.cs` no tienen aserciones ni dependen de xUnit, así que no cambian.

### Plantilla de una clase

```csharp
[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(PermissionTests))]
[ParallelGroup(Tandas.T3)] // la que le toque según la línea base
public class PermissionTests(ApiFactory factory)
{
    private static async Task AssertStatus(HttpResponseMessage response, HttpStatusCode expected) =>
        await Assert.That(response.StatusCode).IsEqualTo(expected);

    [Test]
    [Arguments(Who.Owner, HttpStatusCode.OK)]
    [Arguments(Who.Outsider, HttpStatusCode.NotFound)]
    public async Task Ver_servidor_canales_y_miembros(Who who, HttpStatusCode expected) { … }
}
```

En las clases sin fixture, solo se añade `[NotInParallel(nameof(<Clase>))]`, sin tanda.

`ModerationTests.Hierarchy` pasa a `IEnumerable<Func<(string Action, Who Caller, Who Target, HttpStatusCode Status)>>`, con `yield return () => (action, caller, target, status);` y el mismo doble bucle. La prueba lleva `[MethodDataSource(nameof(Hierarchy))]`.

### Por qué este paralelismo

- Con `[NotInParallel(nameof(<Clase>))]` en cada clase, sus casos van en serie, que es lo que exigen el estado compartido de la fábrica y `LiveKitRealTests`. Las clases distintas corren en paralelo, como las colecciones de xUnit.
- El límite global de `ProcessorCount` reproduce el `maxParallelThreads` por defecto de xUnit. El de TUnit (2 × núcleos) duplicaría las fábricas y conexiones activas, y las esperas con tiempo límite (`HubProbe.WaitForAsync`, 10 s; `AssertNoneAsync`, 800 ms; `EventuallyAsync`, 8 s) serían más sensibles a la carga.
- **Tandas para acotar las fábricas vivas.** xUnit termina una colección antes de empezar otra en el mismo hilo, así que hay como mucho unas N fábricas de clase vivas (N = núcleos). TUnit, en cambio, intercala las clases y mantiene vivas casi todas las fixtures durante casi toda la suite (ver «Vida de las fixtures `PerClass`»). Con 18 fixtures serían 18 hosts con sus servicios en segundo plano (presencia, reconciliaciones, outbox y limpieza) y hasta 144 conexiones. Bajar el límite no lo evita. Por eso las 18 clases con fixture llevan `[ParallelGroup(Tandas.Tn)]`:
  - tandas de 6 clases como máximo (3 tandas: 6 + 6 + 6), así que hay como mucho 6 fábricas de clase vivas, más las que creen los casos en marcha. Cada caso crea como mucho una fábrica propia (`await using`) y los casos de una clase van en serie, así que cada clase suma como mucho una. Con la composición de T-03 (tasks.md), las clases con fixture que crean fábricas propias son:
    - Historia (2026-12-11): se partió de tandas de 4 (5 tandas, pico de 7 en T2); con ellas la media fue 1,76 veces, el usuario eligió la contingencia 1 y aceptó las tandas de 6 con 1,55 veces. Fábricas propias medidas: 8 en T1, 9 en T2 y 6 en T3.
    - **T1:** `ValidationContractTests` (`ValidationContractTests.cs:855`, reloj fijo) `MessageTests` (`MessageTests.cs:196,227,272`) y `AccountTests` (`AccountTests.cs:467`): pico 6 + 3 = **9**;
    - **T2:** `HubTests` (`HubTests.cs:237`), `VoiceTokenTests` (`VoiceTokenTests.cs:79-196`, siete casos) y `AuthTests` (`AuthTests.cs:231,247,263,286`): pico 6 + 3 = **9**, el máximo de la suite;
    - **T3:** ninguna: pico 6.

    Las de `ModerationTests.cs:447,472,495` pertenecen a `ModerationLiveKitFailureTests` (`:442`), sin fixture, y no cuentan para las tandas. Al componer las tandas no hace falta separar esas clases: el límite que se mide es el de las fixtures (≤ 6), y el total se anota aparte;
  - composición: las 18 clases se ordenan por la duración de la línea base (T-03), de mayor a menor, y se agrupan de 6 en 6 consecutivas. Cada tanda dura lo que su clase más lenta, y agrupar las lentas minimiza la suma;
  - las 14 clases sin fixture no llevan tanda: se ejecutan en su fase propia con el límite de `ProcessorCount`, y cada caso libera su fábrica con `await using`.
- **Coste:** cada tanda es una barrera, así que la suite puede tardar más que con xUnit. Lo mide RNF-06.
- **Decisión en T-07 y T-13, no después:**
  - En T-07, el piloto ya usa tandas. Con un contador temporal en `ApiFactory`, que se retira antes de cerrar el lote, se comprueba que las fixtures de una tanda se crean al empezarla y se liberan al terminarla. Por ejemplo, el contador puede distinguir por la pila de llamadas del constructor las fábricas que crea `ClassDataSource` de las que crean los casos. Si TUnit no se comporta como en el proyecto desechable, se para y se consulta al usuario con las alternativas de la «Contingencia».
  - En T-13 se miden con el mismo contador las fábricas de clase vivas (≤ 6), el total de `ApiFactory` vivas durante las tandas (máximo posible: 9 en T1 y T2, 6 + 3; ver arriba; si es mayor, se explica qué casos lo causan) y la duración. Si la duración media supera 1,5 veces la de la línea base, se aplica la «Contingencia», con decisión del usuario.
  - **Aviso para T-13 (no cambia los umbrales):** el `supervisor` estima que las tandas pueden hacer que la suite supere 1,5 veces la duración de xUnit y, por tanto, activar la «Contingencia». Es una estimación, no una medición: se decide con la duración real medida en T-13.
- **Contingencia,** en orden de preferencia:
  0. El usuario aprobó las tandas de 4 (2026-12-11); la contingencia solo se usa si T-07 o T-13 la hacen necesaria, y sigue exigiendo su decisión.
  - **Resuelto (2026-12-11):** tras medir 1,76 veces con tandas de 4, el usuario eligió la opción 1 (tandas de 6) y, con 1,55 veces (97,7 s frente a 63 s), la aceptó como diferencia asumida. No se aplica la opción 2.
  1. Tandas más grandes (6 clases: 3 tandas). Menos barreras y como mucho 6 fábricas.
  2. Sin tandas: se acepta el intercalado de TUnit, con hasta 18 fábricas de clase vivas, como diferencia asumida frente a xUnit. Solo vale si las tres ejecuciones de RNF-03 pasan y, en la de más carga, el pico de conexiones de PostgreSQL (`SELECT count(*) FROM pg_stat_activity`, consultado durante la ejecución) queda por debajo de 300 de 400.
  3. Si ni así es estable, se consulta al usuario antes de tocar `SharedPostgres` o el soporte.

### Línea base y comparación

- **xUnit** (incremento 1, sin cambios en el repositorio):

  ```
  dotnet test api/Nexora.slnx --logger "trx;LogFileName=xunit.trx" --results-directory <scratchpad>/linea-base
  ```

  El nombre de cada caso se toma de `UnitTestResult/@testName`. Si el formato no se puede normalizar, se toma de `UnitTest/TestMethod/@className` y `@name` más los argumentos del nombre. Se normaliza según RF-07.
- **TUnit** (incremento 2):

  ```
  dotnet test api/Nexora.slnx --results-directory <scratchpad>/tunit
  ```

  Se lee el `*.tunit-report.json`: `className` sin el sufijo `(…)` y `displayName`.
- La normalización y la comparación las hace un script desechable en el scratchpad, en PowerShell o Node, que no entra en el repositorio. Solo se guardan las dos listas normalizadas en esta carpeta.
- Comprobación cruzada estática: `grep -c "\[Fact"` + filas de `[InlineData]` + 40 debe coincidir con el total de la línea base. Si no coincide, se explica antes de seguir.

### Reglas de conversión

Las de RF-05 y RF-06 de [specs.md](specs.md), más estas:

- Se conserva el orden de los argumentos y de las aserciones dentro de cada prueba, sin reordenar ni fusionar.
- Para comparar secuencias se usa `IsEquivalentTo(esperado, CollectionOrdering.Matching)`, con `using TUnit.Assertions.Enums;`. Si la línea base ya ordena los dos lados (`MessageTests.cs:168`), se mantiene ese `.Order()` y también se usa `Matching`.
- Si una conversión resulta ambigua, se elige la forma más estricta y se anota en el informe del lote.
- No se cambian nombres de métodos, clases ni archivos. El nombre del caso es parte de la comparación de RF-07.

## 1. Incremento 1: línea base (sin cambios en `api/`)

Este incremento no cambia `api/`. La actualización de paquetes e imágenes que hay en el árbol es una petición aparte del usuario y entra en el commit de referencia, no en este plan.

- **T-01** Precondiciones y versiones:
  - el `supervisor` ha aprobado la T-03 del plan 003 y el usuario ha hecho el commit;
  - `git status` sin cambios en `api/tests`;
  - nuget.org confirma la última versión estable de `TUnit.Engine` y `TUnit.Assertions` y su licencia MIT, y la versión elegida queda anotada.
- **T-02** Ejecución de la línea base con xUnit, con el TRX en el scratchpad. Todo en verde, con duración anotada.
- **T-03** `casos-xunit.txt` en esta carpeta, con el resumen por clase y la comprobación cruzada estática. Se anotan también la duración por clase del TRX (sin datos del equipo) y, a partir de ella, la composición de las tandas.
- **T-04** Revisión del `supervisor`.

## 2. Incremento 2: migración a TUnit

Lotes internos. Antes de empezar, el csproj lleva un `ItemGroup` temporal con `<Compile Remove="X.cs" />` para cada archivo de prueba aún no convertido, y se va vaciando lote a lote. El soporte se convierte en el primer lote. Al final de cada lote se ejecutan `dotnet build` y `dotnet test` sobre lo que compila. El incremento solo se cierra con el `ItemGroup` eliminado.

- **T-05** Infraestructura: `global.json`, csproj (paquetes, sin bajar ninguna versión de las que se quedan, y exclusiones temporales) y `Support/TestExecution.cs` (límite y constantes de las tandas). Entre T-05 y T-06 el proyecto no compila; es esperado.
- **T-06** Soporte: `ApiFactory`, `World`, `HubProbe` y `FixedTime` (nuevo). Las clases privadas duplicadas se borran en el lote de cada archivo (T-08 y T-09).
- **T-07** Lote A (piloto): `PermissionTests`, `IsolationTests`, `EndpointMapTests` y `AvatarImagesTests`. Valida:
  - `WebApplicationFactory` con `PerClass` en un proyecto `Exe`;
  - `[Arguments]`;
  - las pruebas unitarias puras;
  - el error sin `global.json` (RF-01);
  - el error de aserción sin `await`;
  - las tandas: fixtures creadas y liberadas por tanda (contador temporal).
- **T-08** Lote B: `AuthTests`, `AccountTests`, `JwtValidationTests`, `AvatarTests`, `InviteTests` y `ValidationContractTests`.
- **T-09** Lote C:
  - `MessageTests`, `UnreadTests`, `AttachmentTests` y `ChannelE2eeTests`;
  - `HubTests.cs` (3 clases), `HubResilienceTests.cs` (2) y `RevocationTests.cs` (3);
  - `ForwardedHeadersTests` y `MetricsTests`.
- **T-10** Lote D: `VoiceTokenTests`, `VoiceStateTests`, `VoiceWebhookTests`, `VoiceReconcileTests`, `VoiceRevocationTests`, `ModerationTests.cs` (2 clases, con `MethodDataSource`) y `LiveKitRealTests`.
- **T-11** Cierre: sin exclusiones; `grep` sin restos de xUnit; build y test completos en verde.
- **T-12** `casos-tunit.txt`, comparación con `casos-xunit.txt` y recuento de aserciones por archivo.
- **T-13** Estabilidad: dos ejecuciones completas más (tres en total), con la duración y el máximo de fábricas de clase vivas anotados. Aquí se decide, si hace falta, la «Contingencia».
- **T-14** Revisión del `supervisor`.

## 3. Incremento 3: documentación y CI

- **T-15** `.github/workflows/ci.yml:37`: comentario. Los comandos no cambian.
- **T-16** `AGENTS.md:85` y `README.md:142-148`.
- **T-17** Regla de cobertura mínima (RF-09), resumida en la sección «Convenciones» de `AGENTS.md`. La ejecuta el `implementador`.
- **T-18** Verificación final: build y test, `git diff --stat` dentro de los límites de RNF-01 y `scan-leaks` limpio.
- **T-19** Revisión del `supervisor`, que incluye la comprobación de RF-09.

## Archivos afectados

| Área | Nuevos | Modificados |
|---|---|---|
| Raíz | `global.json` | `AGENTS.md`, `README.md` |
| CI | — | `.github/workflows/ci.yml` (solo el comentario de `:37`) |
| Proyecto de pruebas | `Support/TestExecution.cs` | `Nexora.Api.Tests.csproj` |
| Soporte | `Support/FixedTime.cs` | `Support/ApiFactory.cs`, `Support/World.cs`, `Support/HubProbe.cs` |
| Pruebas | — | Los 26 archivos `*Tests.cs`, sin cambios de nombre |
| Plan | `casos-xunit.txt`, `casos-tunit.txt` | `tasks.md` (estado y notas) |
| Plan 003 | — | `.claude/plans/003-vertical-slices-api/tasks.md` (nota, ya añadida al redactar este plan) |

Sin cambios: `api/src/**`, `api/Dockerfile`, `api/.dockerignore`, `api/Nexora.slnx`, `infra/`, `web/`, `desktop/`, `Support/FakeLiveKitRooms.cs`, `Support/Interceptors.cs`, `Support/MembershipFault.cs`, `Support/SharedPostgres.cs`, `Support/SharedServices.cs` y `Support/VoiceTestKit.cs`.

## Cobertura numérica (información para el futuro, no es requisito)

- **Hoy no se mide nada.** `coverlet.collector` sale con xUnit (RF-02) y nadie lo usaba. `Microsoft.Testing.Extensions.CodeCoverage`, la opción del metapaquete `TUnit`, tiene licencia propietaria, por eso no entra (RNF-02).
- **Paquete libre compatible: `coverlet.MTP` 10.1.1**, licencia MIT, de `coverlet-coverage/coverlet`. Comprobado en nuget.org (`.nuspec` y la guía `Coverlet.MTP.Integration.md` que trae el paquete). Es la versión para Microsoft.Testing.Platform de coverlet, con la misma 10.1.1 que `coverlet.collector`. En `net10.0` depende de `Microsoft.Testing.Platform` 2.5.2 y de tres paquetes `Microsoft.Extensions.*` 10.0.14.
- **Comprobado en un tercer proyecto desechable** (TUnit 1.90.6, antes de elegir la 1.91.0, + `coverlet.MTP` 10.1.1, SDK 10.0.403):
  - `dotnet test --project … --coverlet --coverlet-output-format cobertura` genera el informe Cobertura de la biblioteca probada;
  - `--coverlet-threshold 100 --coverlet-threshold-type branch` hace fallar la ejecución con código de salida 14 si no se llega.

  La guía del paquete dice en «Known Limitations» que el umbral «is not yet supported», pero en la 10.1.1 funcionó. Se volvería a comprobar al adoptarlo.
- **Limitaciones conocidas** (de la misma guía):
  - no instrumenta el propio ensamblado de pruebas (aquí no importa: se mide `Nexora.Api`);
  - no combina informes de varios proyectos;
  - el informe trae rutas absolutas del equipo, así que debe quedarse en `TestResults/`.
  - Sin comprobar: que instrumente `Nexora.Api` cargado por `WebApplicationFactory` y el coste en tiempo con Testcontainers.
- **Propuesta, por si se quiere medir más adelante** (este plan no tiene tareas para ella ni añade paquetes):
  - en un plan posterior, no en este, añadir `coverlet.MTP` con la versión fija;
  - configurarlo en un `testconfig.json` del proyecto de pruebas, con `exclude` `[Nexora.Api.Tests]*`, `excludeByFile` `**/Data/Migrations/*.cs` y `**/Program.cs`, y `excludeByAttribute` `GeneratedCode`, `CompilerGenerated` y `ExcludeFromCodeCoverage`;
  - umbral inicial de líneas igual a la medición de la primera ejecución redondeada hacia abajo (aplicado como `Total`), para que no baje. Después, un objetivo del 80 % de líneas y el 70 % de ramas sobre `Nexora.Api`;
  - en CI, el umbral con `--coverlet-threshold` en el paso de pruebas.
- **Resuelto por el usuario (2026-12-11): sin umbral por ahora.** Solo rige RF-09, la regla de las seis categorías. Este apartado queda como información para el futuro: este plan no tiene tareas para él ni añade `coverlet.MTP` ni ningún otro paquete.

## Riesgos y mitigación

| Riesgo | Mitigación |
|---|---|
| Se pierde un caso al convertir (una fila de `[InlineData]`, el `[MemberData]` o un método) | Línea base antes de tocar nada, comparación de listas y totales por método (RF-07) y comprobación cruzada estática |
| Una aserción se debilita y la prueba pasa de forma indebida (colecciones sin orden, aserción sin `await`, `Throws` en lugar de `ThrowsExactly`) | Tabla de RF-06; `TUnitAssertions0002` es error con `TreatWarningsAsErrors`; `grep` de `IsEquivalentTo(` sin `Matching`; recuento de aserciones por archivo; revisión del `supervisor` (RNF-04) |
| Pruebas intermitentes por el paralelismo de TUnit | `[NotInParallel(nameof(<Clase>))]` en todas las clases, `ParallelLimiter` a `ProcessorCount` y tres ejecuciones seguidas (RNF-03); sin `[Retry]` |
| TUnit intercala las clases y mantiene vivas casi todas las fixtures `PerClass` durante casi toda la suite (medido); bajar el límite no lo arregla | `[ParallelGroup]` en tandas de 6 clases con fixture (comprobado en el proyecto desechable: máximo de fixtures vivas = tamaño de la tanda); medición en T-07 y T-13; «Contingencia» con decisión del usuario si la duración supera 1,5 × Decisión 2026-12-11: finalmente tandas de 6 (1,55 veces aceptado por el usuario) |
| Las tandas son barreras y alargan la suite | Composición por duración de la línea base; RNF-06; tandas de 6 o sin tandas como contingencia |
| El orden de los casos dentro de una clase cambia: xUnit lo baraja de forma pseudoaleatoria y TUnit usa otro orden | Ningún caso debería depender del orden. Las tres ejecuciones de RNF-03 lo cubren; si un fallo depende del orden, se trata como intermitente según RNF-03 |
| No se puede convivir con xUnit: la migración es un único cambio grande | Lotes internos con `<Compile Remove>` y piloto que valida el diseño con cuatro clases antes del resto; la revisión del incremento se apoya en la comparación de casos y no solo en leer el diff |
| Falta el `global.json` o está en otra carpeta, y `dotnet test` falla en local o en CI | En la raíz (el `checkout` de CI lo incluye); el error se reproduce en el piloto; documentado en AGENTS.md y README |
| `WebApplicationFactory` en un proyecto `Exe` se comporta distinto (copia de `deps.json`, arranque del host) | El piloto (T-07) usa `ApiFactory` real en cuatro clases; en el proyecto desechable se comprobó que TUnit no lee las propiedades de la fixture |
| Analizadores de TUnit con `TreatWarningsAsErrors` (constantes en `Assert.That`, nulabilidad de `Throws<T>`) | Se corrige el código; no se suprime nada sin permiso del usuario |
| TUnit publica versiones con mucha frecuencia y puede romper algo | Versión exacta fijada; se vuelve a comprobar en T-01; si una actualización rompe algo, se queda la versión comprobada |
| Diferencias de formato en los nombres (xUnit trunca cadenas largas y pone comillas) | Normalización de RF-07; recuento por método obligatorio; las diferencias de formato se verifican fila a fila |
| El plan 003 exige en RNF-08 que las pruebas existentes no cambien desde `9d5cc03` | Nota en su `tasks.md`: la referencia pasa a ser el commit que cierra este plan |
| Los informes de TUnit traen el nombre del equipo y rutas locales | Se quedan en `TestResults/` (ignorado) o en el scratchpad; las listas guardadas solo llevan nombres de casos (RNF-05) |
| `setup-dotnet` o el SDK de CI se comportan distinto con el `global.json` sin `sdk` | No se usa `global-json-file`; el SDK `10.0.x` soporta el runner; el usuario confirma el primer job tras el push |

## Verificación

En cada incremento, con Docker en marcha:

```
dotnet build api/Nexora.slnx
dotnet test api/Nexora.slnx
```

Además:

- Incremento 1: el resumen de VSTest muestra 0 errores; `casos-xunit.txt` cuadra con el recuento estático.
- Incremento 2:
  - `grep -rn "Xunit\|\[Fact\|\[Theory\|InlineData\|MemberData\|IClassFixture\|IAsyncLifetime\|Compile Remove" api/tests --include=*.cs --include=*.csproj` sin resultados.
  - El número de `[NotInParallel(nameof(` es igual al número de clases con `[Test]`.
  - `casos-tunit.txt` es igual a `casos-xunit.txt` tras normalizar (RF-07).
  - Tres ejecuciones en verde.
  - Cada clase con fixture lleva una `[ParallelGroup(Tandas.Tn)]`, ninguna tanda tiene más de 6 clases, ninguna clase sin fixture lleva tanda y el contador temporal ya no está en el código.
  - `git diff --stat <ref>` sin `api/src` (`<ref>`: el commit de referencia).
- Incremento 3: `node .githooks/scan-leaks.mjs --all` limpio y `git diff --stat <ref>` dentro de RNF-01. El usuario confirma la CI tras el push.
- Para trabajar con una clase concreta: `dotnet test api/Nexora.slnx --treenode-filter "/*/*/PermissionTests/*"`. La suite completa es obligatoria al cerrar cada lote y cada incremento.

## Orden de entrega

| Incremento | Contenido | Tareas | Revisión |
|---|---|---|---|
| — | Precondición: incremento 1 del plan 003 aprobado y con commit (cumplida: `eed0350`). Referencia del plan 004: el commit `build(api): actualizar paquetes e imágenes de .NET a las últimas versiones estables` (`a108fc7`, hecho por el usuario; sustituye a `ddce952`) | — | — |
| 1 | Línea base de xUnit (sin cambios en `api/`) | T-01 a T-04 | `supervisor` |
| 2 | Migración completa a TUnit, por lotes internos | T-05 a T-14 | `supervisor` |
| 3 | Documentación, regla de cobertura en AGENTS.md y comentario de CI | T-15 a T-19 | `supervisor` |
| — | Se retoma el plan 003 en su incremento 2 | — | — |

- En cada revisión (T-04, T-14 y T-19), el `supervisor` comprueba además la regla de cobertura mínima (RF-09) en el código nuevo. En este plan, el código nuevo es solo el soporte; la conversión se rige por RF-07.
- Al `supervisor` se le pasan la petición original, este plan, `casos-xunit.txt`, `casos-tunit.txt` y los informes del `implementador`. Máximo dos vueltas de `CAMBIOS REQUERIDOS` por incremento; después se consulta al usuario.
- En el incremento 2, el `supervisor` puede revisar el piloto (T-07) antes de los lotes B a D si el `implementador` encuentra algo que contradiga este diseño. Esa revisión no cuenta como vuelta.
- Commits (los ejecuta el usuario, con Conventional Commits y sin atribución a IA), uno por incremento:
  - incremento 1: `docs(plans): registrar la línea base de casos de xUnit`;
  - incremento 2: `test(api): migrar las pruebas de xUnit a TUnit`;
  - incremento 3: `docs: documentar las pruebas con TUnit y Microsoft.Testing.Platform`.
