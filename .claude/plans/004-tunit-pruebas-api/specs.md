# Pruebas de la API con TUnit: especificaciones

Documentos relacionados: [intent.md](intent.md) · [plan.md](plan.md) · [tasks.md](tasks.md)

Cada requisito tiene un identificador, una descripción y criterios de aceptación (CA) comprobables, en forma Dado/Cuando/Entonces donde aplica. Las rutas de pruebas son relativas a `api/tests/Nexora.Api.Tests/` salvo que se indique otra cosa.

Términos:

- **Caso:** cada resultado de ejecución. Un `[Fact]` es un caso. Un `[Theory]` aporta un caso por cada fila de `[InlineData]` y por cada elemento de su `[MemberData]`.
- **Commit de referencia (`<ref>`):** el commit `build(api): actualizar paquetes e imágenes de .NET a las últimas versiones estables`, hecho por el usuario: `a108fc7`. Sustituye a `ddce952`: contiene `ddce952` más la actualización de paquetes de la API y de las pruebas (familia .NET 10.0.16, `AWSSDK.S3` 4.1.4.3, `Microsoft.NET.Test.Sdk` 18.13.0, `xunit.runner.visualstudio` 4.0.2, `coverlet.collector` 10.1.1), `dotnet-ef` 10.0.16 e imágenes del `api/Dockerfile` (SDK 10.0.405, aspnet 10.0.16). Detalle en plan.md.
- **Línea base:** la ejecución con xUnit en el commit de referencia. Incluye el incremento 1 del plan 003 (pruebas de contrato en `eed0350`) y el plan 004 antes de añadir RF-09: 435 casos, todos superados (316 de `9d5cc03` + 119 nuevos). T-02 la repitió con los paquetes actualizados: 435 de 435 y la misma lista de casos. Es la referencia de todos los recuentos.

## Requisitos funcionales

### RF-01 Ejecución con Microsoft.Testing.Platform

- Hay un `global.json` en la raíz del repositorio con `"test": { "runner": "Microsoft.Testing.Platform" }` y sin sección `sdk`.
- `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx`, lanzados desde la raíz, compilan y ejecutan toda la suite. En CI se lanza `dotnet test api/Nexora.slnx --no-build` tras el build.
- El proyecto de pruebas es una aplicación de Microsoft.Testing.Platform: `OutputType` `Exe` y punto de entrada generado. Lo fijan las propiedades de `TUnit.Engine` y no se declara a mano en el csproj.

**Criterios de aceptación**

- Dado el repositorio con el `global.json`, cuando se ejecuta `dotnet test api/Nexora.slnx` desde la raíz, entonces el resumen muestra el total de casos, 0 errores y 0 omitidos.
- Dado un directorio de trabajo sin `global.json` en sus ancestros, cuando se ejecuta `dotnet test` sobre la solución, entonces falla con «Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK». Esto demuestra que el archivo es necesario; se comprueba una vez en el piloto.
- `dotnet test api/Nexora.slnx --no-build` funciona tras `dotnet build api/Nexora.slnx`, igual que en `.github/workflows/ci.yml:36-38`.

### RF-02 Paquetes

- Se eliminan del csproj `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk` y `coverlet.collector` (`Nexora.Api.Tests.csproj:12,15,18,19`), y también `<Using Include="Xunit" />` (`:22-24`).
- Se añaden `TUnit.Engine` y `TUnit.Assertions`, con la misma versión fija (sin rangos ni comodines) y licencia MIT comprobada en nuget.org.
- No se añade ningún otro paquete. `Microsoft.AspNetCore.Mvc.Testing` y `Microsoft.AspNetCore.SignalR.Client` (10.0.16) y `Testcontainers.PostgreSql` y `Testcontainers.Redis` (4.17.0) se quedan con la versión del commit de referencia. No se baja ninguna versión.
- `TreatWarningsAsErrors=true` (`:8`) se mantiene.

**Criterios de aceptación**

- `grep -rn "xunit\|Xunit\|coverlet\|Microsoft.NET.Test.Sdk" api/tests --include=*.cs --include=*.csproj` no devuelve nada.
- `dotnet list api/tests/Nexora.Api.Tests package` muestra exactamente seis paquetes directos: los cuatro que se quedan, con una versión igual o mayor que la del commit de referencia, y los dos de TUnit.
- `dotnet build api/Nexora.slnx` termina con 0 advertencias y 0 errores.

### RF-03 Fixtures y ciclo de vida

- Las 18 clases con `IClassFixture<ApiFactory>` pasan a declarar `[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]` en la clase y conservan el constructor primario `(ApiFactory factory)`. Hay una instancia de `ApiFactory` por clase, compartida por todos sus casos, como hoy. Su vida queda acotada por la tanda de RF-04.
- `ApiFactory` implementa `IAsyncInitializer` en lugar de `IAsyncLifetime`, con `using TUnit.Core.Interfaces;` (sin él, CS0246):
  - `InitializeAsync()` no cambia de contenido;
  - se elimina `Task IAsyncLifetime.DisposeAsync()` (`Support/ApiFactory.cs:79`), porque TUnit libera la instancia con `WebApplicationFactory.DisposeAsync`.
- Las fábricas que las pruebas crean con `new ApiFactory()` y `await factory.InitializeAsync()` funcionan sin cambios: el método conserva nombre y firma.
- `SharedPostgres`, `SharedRedis` y `SharedMinio` (`Support/SharedPostgres.cs`, `Support/SharedServices.cs`) no cambian. Siguen siendo un contenedor por proceso, iniciado bajo demanda y limpiado por el reaper de Testcontainers.
- No hay `ICollectionFixture` ni `[Collection]` que convertir.
- Los relojes fijos privados `FixedTime` (`HubTests.cs:307`) y `FrozenTime` (`ValidationContractTests.cs:845`), idénticos, se sustituyen por una sola clase pública `Support/FixedTime.cs`, `sealed class FixedTime(DateTimeOffset now) : TimeProvider` con `GetUtcNow() => now`. Es la única refactorización de pruebas permitida además de la conversión.

**Criterios de aceptación**

- Dada una clase con fixture, cuando se ejecutan sus casos, entonces todos reciben la misma instancia de `ApiFactory`, inicializada una sola vez antes del primero y liberada después del último de su tanda. Se comprueba indirectamente porque pasan los casos que dependen del estado compartido de la fábrica:
  - los recuentos del `FakeLiveKitRooms` compartido (`ModerationTests.cs:16`, p. ej. `:79-80`);
  - las lecturas completas de `factory.Logs` (p. ej. `AccountTests.cs:453`);
  - `GroupReconciliationService.RunOnceAsync` sobre la base de datos de la clase (`AccountTests.cs:485-510`).
- `grep -rn "IClassFixture\|IAsyncLifetime\|ICollectionFixture" api/tests` no devuelve nada.
- `grep -rn "class FixedTime\|class FrozenTime" api/tests` solo devuelve `Support/FixedTime.cs`. `PresenceReaperTests` y `CreateInvite_caducidad_en_la_frontera_exacta_con_reloj_fijo` pasan con la clase común.

### RF-04 Paralelismo y aislamiento

- Las 32 clases de prueba llevan `[NotInParallel(nameof(<Clase>))]`, con el nombre de la propia clase como clave. Sus casos se ejecutan en serie entre sí y en paralelo con los de otras clases, como en xUnit, donde cada clase es una colección.
- **Tandas.** Las 18 clases con fixture llevan además `[ParallelGroup(Tandas.Tn)]`, con 6 clases como máximo por tanda. TUnit ejecuta las tandas una tras otra y, dentro de cada una, sus clases en paralelo. Las fixtures de una tanda se crean al empezarla y se liberan al terminarla. Sin tandas, TUnit intercala las clases y mantiene vivas casi todas las fixtures durante casi toda la suite, y bajar el límite no lo evita (medido; ver plan.md).
  - Composición: las clases se ordenan por la duración de la línea base (T-03), de mayor a menor, y se agrupan de 6 en 6 consecutivas (3 tandas, T1 a T3; ver la historia en la decisión del 2026-12-11 de abajo).
  - Las 14 clases sin fixture no llevan tanda.
- Un atributo de ensamblado `[assembly: ParallelLimiter<ProcessorCountLimit>]` limita el total de casos simultáneos a `Environment.ProcessorCount`, como el `maxParallelThreads` por defecto de xUnit 2.
- No se usan `[Retry]`, `[Timeout]` ni `[Skip]`. `[ParallelGroup]` solo se usa para las tandas.
- Si en T-13 la duración supera 1,5 veces la de la línea base, se aplica la «Contingencia» de plan.md (tandas de 6 o aceptar el intercalado), con decisión del usuario.

**Criterios de aceptación**

- El número de `[NotInParallel(nameof(` es igual al número de clases con `[Test]` (32 más las que añada el incremento 1 del plan 003, si las hay). Se comprueba con `grep`.
- Dado `LiveKitRealTests` (dos casos que usan `TestcontainersSettings.ExposeHostPortsAsync`, `LiveKitRealTests.cs:60`), cuando se ejecuta la suite, entonces sus casos no se solapan.
- Con el contador temporal de T-07 y T-13, el máximo de fábricas de clase vivas a la vez es ≤ 6 (tandas de 6). El total de `ApiFactory` vivas, contando las que crean los casos, puede superarlo: cada clase con fixture que crea fábricas propias suma como mucho una (un caso en curso, con `await using`). Con tandas de 6 son `ValidationContractTests`, `MessageTests` y `AccountTests` en T1 (pico 9), `HubTests`, `VoiceTokenTests` y `AuthTests` en T2 (pico 9) y ninguna en T3 (pico 6), así que el máximo posible es 6 + 3 = 9 (detalle con `ruta:línea` en plan.md, «Por qué este paralelismo»). Si se mide más, se explica qué casos lo causan.
  - **Decisión (2026-12-11):** con tandas de 4 la media fue 1,76 veces la línea base; el usuario eligió la contingencia 1 (tandas de 6, 3 tandas) y, tras medir 97,7 s (1,55 veces los 63 s de xUnit), la aceptó como diferencia asumida: los 3 s por encima del umbral de 1,5 caben en la dispersión entre ejecuciones (unos 10 s). Rige ahora: tandas de 6, como mucho 6 fábricas de clase vivas y pico total de 9 en T1 y T2 (medido: 8 en T1, 9 en T2, 6 en T3).
- Ninguna tanda tiene más de 6 clases, y toda clase con fixture tiene una.
- No aparecen «too many clients» de PostgreSQL ni tiempos agotados de `HubProbe.WaitForAsync` en las tres ejecuciones de RNF-03.

### RF-05 Conversión de atributos y datos

| xUnit | TUnit |
|---|---|
| `[Fact]` | `[Test]` |
| `[Theory]` con N filas `[InlineData(...)]` | `[Test]` con N filas `[Arguments(...)]`, mismos valores y mismo orden |
| `[MemberData(nameof(M))]` con `IEnumerable<object[]>` (`ModerationTests.cs:48-62,64`) | `[MethodDataSource(nameof(M))]` con `IEnumerable<Func<(…)>>` tipado y los mismos elementos |
| Método `public void` con aserciones (`AttachmentTests.cs:284` y `:287`, `EndpointMapTests.cs:99`) | `public async Task` |
| Helper síncrono con aserciones (`PermissionTests.cs:11-12`) | `async Task` con `await` en todas sus llamadas |
| `IClassFixture<ApiFactory>` | ver RF-03 |
| `Skip`, `Trait`, `Timeout`, `ITestOutputHelper` | no se usan (`grep` sin resultados): no hay nada que convertir |

**Criterios de aceptación**

- Por cada método, el número de filas `[Arguments]` es igual al de filas `[InlineData]` de la línea base.
- `Hierarchy()` sigue produciendo 40 elementos (4 acciones × 10 filas de la matriz).
- `grep -rn "\[Fact\|\[Theory\|InlineData\|MemberData" api/tests --include=*.cs` no devuelve nada.

### RF-06 Conversión de aserciones

Cada `Assert.*` de xUnit pasa a `await Assert.That(...)` con una semántica igual o más estricta:

| xUnit | TUnit | Nota |
|---|---|---|
| `Assert.Equal(e, a)` con escalares, cadenas, tuplas o records | `await Assert.That(a).IsEqualTo(e)` | |
| `Assert.Equal(seqE, seqA)` con secuencias | `await Assert.That(seqA).IsEquivalentTo(seqE, CollectionOrdering.Matching)` | **Nunca** `IsEquivalentTo` sin `Matching`: por defecto ignora el orden y debilita la prueba |
| `Assert.Equal(bytesE, bytesA)` con `byte[]` (`AttachmentTests.cs:73`, `AvatarTests.cs:162`) | `await Assert.That(bytesA).IsEquivalentTo(bytesE, CollectionOrdering.Matching)` | `IsEqualTo` compara los arrays por referencia y falla con el mismo contenido (comprobado) |
| `Assert.NotEqual` | `IsNotEqualTo` | |
| `Assert.True` / `Assert.False` | `IsTrue()` / `IsFalse()` | |
| `Assert.Null` / `Assert.NotNull` | `IsNull()` / `IsNotNull()` | |
| `Assert.Empty` / `Assert.NotEmpty` | `IsEmpty()` / `IsNotEmpty()` | |
| `var x = Assert.Single(c)` / `Assert.Single(c, p)` | `var x = await Assert.That(c).HasSingleItem()` / `HasSingleItem(p)` | Ambas devuelven el elemento |
| `Assert.Equal(x, Assert.Single(c).Prop)` anidado (`LiveKitRealTests.cs:135`; también `Assert.True(Assert.Single(c).Prop)` en `:201-226`) | `var item = await Assert.That(c).HasSingleItem();` y después `await Assert.That(item.Prop).IsEqualTo(x)` | Se saca a una variable: el elemento solo existe tras esperar `HasSingleItem()` |
| `Assert.Contains(x, c)` / `Assert.Contains(c, p)` | `Assert.That(c).Contains(x)` / `Contains(p)` | |
| `Assert.DoesNotContain(...)` | `DoesNotContain(...)` | |
| `Assert.DoesNotContain(sub, s, StringComparison.OrdinalIgnoreCase)` (`ChannelE2eeTests.cs:153`, `ModerationTests.cs:231`) | `await Assert.That(s).DoesNotContain(sub).IgnoringCase()` | Sin `IgnoringCase()` la comprobación sería más débil (comprobado que existe y falla con otra capitalización) |
| `Assert.Contains(sub, s)`, `StartsWith(sub, s)`, `EndsWith(sub, s)` | `Assert.That(s).Contains(sub)`, `StartsWith(sub)`, `EndsWith(sub)` | El orden de los argumentos se invierte |
| `Assert.InRange(v, lo, hi)` | `Assert.That(v).IsBetween(lo, hi)` | Inclusivo en ambos extremos, como xUnit |
| `Assert.IsType<T>(o)` | `IsOfType(typeof(T))` | Tipo exacto en ambos. `IsTypeOf<T>()` de TUnit 1.91.0 acepta derivadas (verificado), así que no equivale |
| `await Assert.ThrowsAsync<T>(f)` | `await Assert.That(f).ThrowsExactly<T>()` | Tipo exacto en ambos |
| `Assert.ThrowsAny<T>` / `ThrowsAnyAsync<T>` | `await Assert.That(f).Throws<T>()` | Devuelve `T?`: se usa `!` si se lee la excepción (`MetricsTests.cs:71-72`) |
| `Assert.All(c, x => Assert.…)` | `foreach (var x in c) await Assert.That(…)…` | |
| Aserción dentro de `lock` (`Support/HubProbe.cs:89-90`) | Copia de la lista bajo el `lock` y aserción fuera | No se puede usar `await` dentro de un `lock` |

**Criterios de aceptación**

- `dotnet build` pasa con `TreatWarningsAsErrors`. Una aserción sin `await` da el error `TUnitAssertions0002` (comprobado), así que ninguna aserción queda sin evaluar.
- `grep -rn "IsEquivalentTo(" api/tests --include=*.cs` solo devuelve llamadas con `CollectionOrdering.Matching`, salvo que la línea base comparara conjuntos sin orden. Hoy no hay ninguna (ver plan.md).
- No hay `#pragma warning disable`, `SuppressMessage` ni `NoWarn` nuevos.
- Por archivo, el número de aserciones después (`Assert.That(`) es igual al de antes (`Assert.`). Si no lo es, la diferencia se explica caso por caso en el informe; por ejemplo, un `Assert.All` que pasa a bucle.

### RF-07 Conservación de casos

- Antes de migrar se genera `casos-xunit.txt` en esta carpeta a partir del TRX de la línea base. Al terminar se genera `casos-tunit.txt` a partir del informe JSON de TUnit (`*.tunit-report.json`).
- Formato de cada archivo: una línea por caso, ordenadas por ordinal. Cada línea es `<Clase>.<Método>` o `<Clase>.<Método>(<v1>, <v2>, …)`, normalizada así:
  - sin el espacio de nombres;
  - sin el sufijo de parámetros del constructor que TUnit añade a la clase (`AccountTests(ApiFactory)`);
  - sin los nombres de parámetro de xUnit (`who: `);
  - sin las comillas de las cadenas.

  Filas que exigen cuidado al normalizar, y que se revisan a mano si no cuadran:
  - `null` en `[InlineData]`: xUnit y TUnit lo muestran como `null`; se conserva tal cual y no se confunde con la cadena `"null"`.
  - Caracteres de control: `\u0001` en `AttachmentTests.cs:283` y `ValidationContractTests.cs:128`. Cada informe lo escribe a su manera (escapado o literal), así que se normaliza al escape `\u0001`.
  - Comillas, dos puntos y barras inversas dentro de las cadenas: `AttachmentTests.cs:280` (`C:\\Users\\…`), `:282` (`a"b<c>:d.txt`) y `ValidationContractTests.cs:110` (`Ana <ana@example.com>`). Quitar comillas o el prefijo `nombre: ` no debe tocar las comillas, los `:` ni las barras que forman parte del valor. Solo se elimina el prefijo `<identificador>: ` al principio de cada argumento.
  - Cadenas con espacios iniciales o finales (`"   "`, `"  ...  "`): se conservan los espacios.

  Los archivos no incluyen nombres de equipo, de usuario, rutas ni duraciones.
- Al final del archivo, un bloque de resumen con el total de casos, el número de clases y el total por clase.

**Criterios de aceptación**

- El total de casos de TUnit es igual al de la línea base.
- Para cada `<Clase>.<Método>`, el número de casos es igual en ambos archivos.
- Las líneas con argumentos coinciden una a una después de normalizar. Si alguna difiere solo por el formato del nombre (p. ej., xUnit trunca las cadenas largas), se lista en el informe y el `supervisor` comprueba fila a fila que `[InlineData]` y `[Arguments]` coinciden.
- En ambas ejecuciones: 0 errores, 0 omitidos y todos los casos superados.
- El total coincide con el recuento estático: número de `[Fact]` + filas de `[InlineData]` + 40 elementos de `Hierarchy()`.

### RF-08 Coordinación con el plan 003

- `.claude/plans/003-vertical-slices-api/tasks.md` lleva una nota breve (añadida al redactar este plan):
  - el plan 004 se ejecuta entre su incremento 1 y su incremento 2;
  - desde el incremento 2, `EndpointMapTests`, `ValidationContractTests`, `ValidationBehaviorTests` y `ArchitectureTests` son TUnit;
  - se listan los ajustes que necesitará al retomarse.
- Este plan no reescribe el 003.

**Criterios de aceptación**

- La nota existe e incluye los ajustes: la referencia de RNF-08 y T-31, la mención de `[Fact]`/`[Theory]` de su `intent.md` y el `--filter` de su `plan.md`.
- Este plan empieza solo cuando el `supervisor` ha aprobado la T-03 del plan 003 y el usuario ha hecho el commit de ese incremento. Cumplido: T-03 aprobada y commit `eed0350`.

### RF-09 Cobertura mínima de pruebas

Regla general fijada por el usuario. En este proyecto, «pruebas unitarias» incluye las de integración con `WebApplicationFactory` (`ApiFactory`), que son casi todas las de la API.

Cada componente nuevo o modificado de la API tiene pruebas de estas categorías:

| # | Categoría | Obligatoria | Qué se valida | Ejemplos en Nexora |
|---|---|---|---|---|
| 1 | Camino exitoso (happy path) | Sí | Que el componente funciona con datos válidos | Crear un mensaje válido devuelve 201 con autor e id (`MessageTests.cs:22`) |
| 2 | Validaciones y reglas de negocio | Sí | Restricciones y reglas del dominio | Un nombre de canal o de servidor de 101 caracteres da 400 (`PermissionTests.cs:92,119`); `e2ee` en un canal de texto se rechaza (`ChannelE2eeTests`) |
| 3 | Casos límite | Sí | Valores extremos, fronteras y situaciones poco habituales | Un nombre de exactamente 100 caracteres se acepta y uno de 101 no (la frontera de 100 está cubierta en `ValidationContractTests`, «Fronteras del lado válido»: `CreateServer_nombre_en_el_limite`, `RenameServer_nombre_de_100_caracteres`, `CreateChannel_posicion_en_el_limite_y_nombre_de_100_caracteres` y `UpdateChannel_posicion_en_el_limite_y_nombre_de_100_caracteres`); listas vacías, valores nulos, caducidad en el instante exacto con reloj fijo (`ValidationContractTests`, `CreateInvite_caducidad_en_la_frontera_exacta_con_reloj_fijo`) |
| 4 | Manejo de errores y excepciones | Sí | Que los errores se controlan bien | LiveKit caído con `FakeLiveKitRooms.Fail` (`ChannelE2eeTests.cs:106`, `ModerationTests.cs:456`); entidad inexistente da 404; datos inválidos dan `ValidationProblem` |
| 5 | Comportamientos negativos | Sí | Que se rechaza lo que no se debe permitir | Un usuario que no es miembro recibe 404 y un Member recibe 403 en una acción de Admin (`PermissionTests.cs:18,31`) |
| 6 | Interacciones y dependencias | Según el componente | Que las dependencias se usan bien y con los parámetros esperados | Llamadas registradas en `FakeLiveKitRooms` (`Rooms.Count(...)`, p. ej. `ModerationTests.cs:79-80`); estado del almacén con `IObjectStorage.GetSizeAsync` (`AttachmentTests.cs:213,220`); que no se publica el evento de SignalR si falla la validación (`HubProbe.AssertNoneAsync`, `Support/HubProbe.cs:86`) |

Cómo se verifica la categoría 6 en este proyecto:

- Con dobles propios y pruebas de integración: `FakeLiveKitRooms`, el `TimeProvider` sustituido (`Support/FixedTime.cs`), interceptores de EF (`Support/Interceptors.cs`), `factory.Logs` y `HubProbe`.
- No se añade ninguna librería de mocks (NSubstitute, Moq…), porque AGENTS.md prohíbe las dependencias no pedidas. Si algún caso la necesitara, se pregunta al usuario.

Alcance:

- Se aplica a todo código nuevo o modificado de la API desde este plan. Sobre todo, a cada slice del plan 003 (handler, validador y endpoint), desde su incremento 2.
- **En este plan solo se convierten las pruebas existentes.** No se completan las categorías que falten en pruebas antiguas, porque eso cambiaría el criterio de «mismos casos» (RF-07). Si al convertir se ven huecos evidentes, se anotan en «Deuda de cobertura» de [tasks.md](tasks.md) y no se cubren en este plan.
- La regla pide categorías de casos, no un porcentaje. La cobertura numérica queda fuera de los requisitos (ver «Cobertura numérica» en [plan.md](plan.md)).
- La regla, resumida, se copia a la sección «Convenciones» de `AGENTS.md` para que sea general (T-17).

**Criterios de aceptación**

- `AGENTS.md` («Convenciones») incluye las seis categorías, su obligatoriedad, que las de integración cuentan como pruebas unitarias y que no se usan librerías de mocks sin permiso.
- En cada revisión del `supervisor` (T-04, T-14 y T-19), el informe dice si el código nuevo cumple la regla. En este plan, el código nuevo es solo el soporte: `Support/FixedTime.cs` y `Support/TestExecution.cs`. La conversión se rige por RF-07.
- La sección «Deuda de cobertura» de [tasks.md](tasks.md) recoge los huecos vistos al convertir, o dice «ninguno».

## Requisitos no funcionales

### RNF-01 Producción intacta

Solo cambian `api/tests/Nexora.Api.Tests/**`, el `global.json` nuevo de la raíz, `AGENTS.md`, `README.md`, el comentario de `.github/workflows/ci.yml` y los archivos de esta carpeta.

**Criterios de aceptación**

- `git diff --stat <ref>` (commit de referencia) del plan completo no incluye `api/src`, `api/Dockerfile`, `infra/`, `web/` ni `desktop/`.

### RNF-02 Dependencias y licencias

- `TUnit.Engine` y `TUnit.Assertions` llevan licencia MIT. Sus dependencias transitivas en `net10.0` (`TUnit.Core`, `Microsoft.Testing.Platform`, `Microsoft.Testing.Platform.MSBuild` y `Microsoft.Testing.Extensions.TrxReport.Abstractions`) también son MIT.
- No entran `Microsoft.Testing.Extensions.CodeCoverage` (licencia propietaria) ni `Microsoft.Testing.Extensions.Telemetry`.
- Si la restauración muestra un aviso de auditoría de NuGet, se consulta al usuario. No se suprime.

**Criterios de aceptación**

- `dotnet list api/tests/Nexora.Api.Tests package --include-transitive` no muestra `CodeCoverage`, `Telemetry` ni `ApplicationInsights`.

### RNF-03 Estabilidad

La suite completa con TUnit pasa **tres veces seguidas**, sin cambios entre ejecuciones y con Docker en marcha.

Estas ejecuciones también cubren el cambio de orden de los casos dentro de cada clase: xUnit los baraja de forma pseudoaleatoria y TUnit usa otro orden (comprobado). Ningún caso debería depender de ese orden; si un fallo depende de él, se trata como intermitente.

Si aparece un fallo intermitente:

- se investiga la causa, sin añadir `[Retry]` ni repetir hasta que pase;
- si la causa es el paralelismo, se endurece (tandas más pequeñas o un límite menor);
- si la solución exige tocar el soporte más allá de la conversión, se consulta al usuario.

**Criterios de aceptación**

- El informe del incremento 2 incluye el resumen (total, errores y duración) de las tres ejecuciones.

### RNF-04 Rigor de las aserciones

Ninguna conversión hace que una prueba pase en un caso en que antes fallaba. Se aplica la tabla de RF-06 sin excepciones no justificadas.

**Criterios de aceptación**

- El `supervisor` revisa todas las comparaciones de colecciones y de excepciones, y una muestra de al menos un archivo por lote, frente a la línea base (`git diff`).

### RNF-05 Privacidad y datos

- Las pruebas siguen usando datos ficticios (`{guid}@example.com` en `Support/ApiFactory.cs:112`).
- Los informes de TUnit (HTML y JSON, con nombre de equipo y rutas locales) se quedan en `TestResults/`, ignorado por git (`.gitignore:29`), o en el scratchpad. Nunca se copian al repositorio.

**Criterios de aceptación**

- `casos-xunit.txt` y `casos-tunit.txt` solo contienen nombres de pruebas y argumentos.
- `node .githooks/scan-leaks.mjs --all` termina limpio.

### RNF-06 Tiempo de ejecución

La duración de la suite se registra en la línea base y después de migrar. Si la de TUnit supera 1,5 veces la de xUnit, se informa al usuario y se decide en T-13 la «Contingencia» de las tandas (plan.md) antes de cerrar el incremento. Aviso: el `supervisor` estima que con las tandas es posible superar ese 1,5; el umbral no cambia y se decide con la medición real de T-13.

**Criterios de aceptación**

- Las dos duraciones aparecen en `tasks.md` (notas de T-02 y T-13).

### RNF-07 Documentación y CI

- `AGENTS.md:85`: las pruebas usan TUnit sobre Microsoft.Testing.Platform, activado por el `global.json` de la raíz, y para filtrar se usa `--treenode-filter "/*/*/<Clase>/*"`, no `--filter`.
- `README.md:142-148`: lo mismo, en una frase y un ejemplo.
- `.github/workflows/ci.yml:37`: el comentario menciona TUnit y el `global.json`. Los comandos no cambian.

**Criterios de aceptación**

- Los tres archivos están actualizados. El usuario confirma el primer job `api` en verde tras el push, porque la CI no se puede ejecutar en local.
