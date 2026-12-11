# Pruebas de la API con TUnit: intención

Documentos relacionados: [specs.md](specs.md) · [plan.md](plan.md) · [tasks.md](tasks.md)

## Contexto

Esta documentación (intención, requisitos, diseño técnico y tareas) guía una implementación posterior. Escribir estos cuatro documentos no implementa nada. La carpeta se llama `004-tunit-pruebas-api` (numerada tras `003-vertical-slices-api`) y va en ASCII.

Petición original del usuario:

> «es posible que puedas cambiar todos los tests unitarios usando la libreria TUnit ?»

Después, sobre el orden propuesto, confirmó:

> «Te parece bien ese orden, con el incremento 1 en xUnit y migrando después => si y como un plan SDD propio»

Hoy, `api/tests/Nexora.Api.Tests` es el único proyecto de pruebas .NET de la solución (`api/Nexora.slnx:5-7`). Usa xUnit 2.9.3 sobre VSTest (`Nexora.Api.Tests.csproj:12-23`). Casi todas las pruebas son de integración:

- `ApiFactory` es un `WebApplicationFactory<Program>` (`Support/ApiFactory.cs:33`) que corre contra PostgreSQL, Redis y MinIO reales, levantados con Testcontainers y compartidos por todo el proceso (`Support/SharedPostgres.cs:9-17`, `Support/SharedServices.cs:11-44`).
- LiveKit es un doble (`Support/FakeLiveKitRooms.cs`), salvo en `LiveKitRealTests`.
- Unas pocas pruebas son unitarias puras, como `AvatarImagesTests` y `AttachmentTests.Sanear_nombres`.

Las pruebas de `web/` son de Vitest y las de `desktop/` son de Rust: no entran en este plan.

El plan 003 (vertical slices) tiene un incremento 1 que añade en xUnit `EndpointMapTests.cs` y `ValidationContractTests.cs`. Al redactar este plan, el primer archivo existe y el segundo se está escribiendo. Ambos entran en la migración.

## Problema

- El usuario quiere sustituir xUnit por TUnit en todas las pruebas de la API.
- Cambiar el framework de 32 clases y 435 casos en ejecución (la línea base que deja el incremento 1 del plan 003) puede perder casos sin que nadie lo note: una fila de `[InlineData]` olvidada o un `[MemberData]` mal convertido no dan error. También puede debilitar aserciones, por ejemplo con una comparación de colecciones que deja de exigir el orden.
- TUnit cambia el modelo de ejecución:
  - Corre sobre Microsoft.Testing.Platform en lugar de VSTest. Con el SDK de .NET 10, `dotnet test` falla si no se activa ese modo en `global.json`.
  - Por defecto ejecuta en paralelo todas las pruebas, también las de una misma clase, e intercala clases manteniendo vivas sus fixtures. Hoy xUnit ejecuta en serie las pruebas de cada clase, y muchas comparten la `ApiFactory` de su clase: logs, `FakeLiveKitRooms`, servicios en segundo plano y la base de datos entera. Sin control, aparecerían pruebas intermitentes.
- El plan 003 usa estas pruebas como red de seguridad. Por eso la migración no puede tocar el código de producción ni cambiar lo que se comprueba.

## Objetivo

Migrar a TUnit todas las pruebas de `api/tests/Nexora.Api.Tests` con estas condiciones:

- se ejecutan **los mismos casos** que antes, sin perder ninguno, y todos en verde;
- se mantiene el mismo aislamiento entre pruebas;
- `api/src` no cambia;
- se mantiene el comando `dotnet test api/Nexora.slnx` en local y en CI.

Más tarde, el usuario pidió fijar una regla general de cobertura mínima de las pruebas y anotarla en este plan:

> «dejemos como regla general esto para los test unitaros, anotalos en plan 004, cual es la covertura minima que debe tener los test:»

A continuación dio seis categorías: camino exitoso, validaciones y reglas de negocio, casos límite, manejo de errores y excepciones, y comportamientos negativos (las cinco obligatorias), más interacciones y dependencias (según el componente). Quedan recogidas en RF-09 de [specs.md](specs.md).

## Resultado esperado

- Dependencias del csproj de pruebas:
  - salen `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk` y `coverlet.collector`, y también el `using` global de `Xunit`;
  - entran `TUnit.Engine` y `TUnit.Assertions`, con versión fija y licencia MIT.
- Un `global.json` en la raíz del repositorio activa Microsoft.Testing.Platform en `dotnet test`. Los comandos de AGENTS.md, README y CI no cambian.
- Las 32 clases usan `[Test]` y `await Assert.That(...)`, más `[Arguments]` y `[MethodDataSource]` donde había teorías. Las 18 clases con fixture usan además `[ClassDataSource<ApiFactory>]` y una tanda (`[ParallelGroup]`).
- Una línea base de casos de xUnit (`casos-xunit.txt`) y su equivalente en TUnit (`casos-tunit.txt`), guardadas en esta carpeta, demuestran que no se pierde ningún caso.
- La suite completa pasa tres veces seguidas sin cambios entre ejecuciones.
- `git diff` no toca `api/src`, `infra/`, `web/` ni `desktop/`.
- AGENTS.md y README explican que las pruebas usan TUnit y cómo filtrarlas.
- La regla de cobertura mínima (RF-09) queda en este plan y, resumida, en «Convenciones» de `AGENTS.md`.
- El plan 003 lleva una nota sobre el orden y sobre lo que debe ajustar (ver RF-08 de [specs.md](specs.md)).

## Decisiones del usuario

1. **Alcance:** todas las pruebas de `api/tests/Nexora.Api.Tests`, incluidas las de integración y las que añada el incremento 1 del plan 003 (`EndpointMapTests.cs`, `ValidationContractTests.cs` y el soporte que añada). Vitest y Rust quedan fuera.
2. **Orden:** primero el incremento 1 del plan 003, en xUnit. Después, este plan. Al final, los incrementos 2 y siguientes del plan 003, ya con TUnit.
3. **Plan SDD propio** (este).
4. **Sin tocar el código de producción** de `api/src`.
5. **Criterio central:** tras la migración se ejecutan los mismos casos que antes, con las teorías expandidas en casos, sin perder ninguno y todos en verde. Se demuestra con el recuento de antes y de después y con una lista de nombres comparable.
6. Cada incremento termina con `dotnet build api/Nexora.slnx` y `dotnet test api/Nexora.slnx` en verde, con Docker en marcha, y con la revisión del `supervisor`.
7. La licencia de TUnit debe ser libre. No se añaden más dependencias de las necesarias. La cobertura solo se sustituye si alguien la usa (nadie la usa; ver plan.md).
8. **Regla general de cobertura mínima** (RF-09): seis categorías de casos para todo código nuevo o modificado de la API, que se anotan en este plan. El alcance (solo código nuevo, no las pruebas antiguas convertidas) y la verificación de la categoría 6 sin librerías de mocks son decisiones por defecto de este plan, coherentes con el criterio de «mismos casos» y con AGENTS.md.

9. **Confirmación de las decisiones por defecto (2026-12-11).** El usuario aceptó las siete recomendaciones del plan:
   - `TUnit.Engine` y `TUnit.Assertions`, sin el metapaquete (decisión por defecto 1);
   - paralelismo limitado al número de núcleos (4);
   - tandas de 6 clases con `[ParallelGroup]` (3 tandas; inicialmente 4 clases, ver la decisión de abajo);
   - conversión manual por reglas, sin `TUXU0001` (8);
   - sin `--minimum-expected-tests` en CI (9);
   - `casos-xunit.txt` y `casos-tunit.txt` versionados en esta carpeta (6);
   - commit del incremento 1 del plan 003 antes de empezar: ya está hecho.
10. **Commits de referencia:** `2566f43` (plan 003), `eed0350` (pruebas de contrato del incremento 1 del plan 003) y `ddce952` (plan 004 antes de RF-09). Tras la decisión 12, la línea base y la comprobación de «producción intacta» ya no se miden contra `ddce952`, sino contra el commit `build(api): actualizar paquetes e imágenes de .NET a las últimas versiones estables`, hecho por el usuario: `a108fc7` (en los documentos, «commit de referencia» o `<ref>`).
11. **Cobertura numérica: sin umbral por ahora.** Solo rige RF-09. El apartado de plan.md queda como información, sin tareas ni paquetes en este plan.
12. **Línea base con paquetes actualizados.** El usuario pidió:

    > «actualicemos toda la linea base y paquetes a lo mas actual»

    Se actualizaron los paquetes de la API y de las pruebas (familia .NET 10.0.16, `AWSSDK.S3` 4.1.4.3, `Microsoft.Bcl.Cryptography` 10.0.16, `Microsoft.NET.Test.Sdk` 18.13.0, `xunit.runner.visualstudio` 4.0.2, `coverlet.collector` 10.1.1), `dotnet-ef` 10.0.16 y las imágenes del `api/Dockerfile` (SDK 10.0.405, aspnet 10.0.16), y se repitió la línea base: 435 de 435 y la misma lista de casos. Ese cambio va en el commit de referencia de la decisión 10, no en este plan, y la migración no baja ninguna de esas versiones.

## Decisiones por defecto

Las propuso este plan y el usuario las confirmó todas (decisión 9). Se detallan en [plan.md](plan.md).

1. **Paquetes: `TUnit.Engine` y `TUnit.Assertions`** (1.91.0, MIT; decisión del usuario, ver la nota de versión al final de esta sección) en lugar del metapaquete `TUnit`. El metapaquete añade tres extensiones:
   - `Microsoft.Testing.Extensions.CodeCoverage`, con licencia propietaria de Microsoft (no libre);
   - `Microsoft.Testing.Extensions.Telemetry`, que envía telemetría de uso a Microsoft salvo que se desactive;
   - `Microsoft.Testing.Extensions.TrxReport`.

   Nadie usa la cobertura ni el TRX. Se comprobó, en un proyecto desechable fuera del repositorio, que los dos paquetes bastan para compilar y para ejecutar con `dotnet test`.
2. **`global.json` en la raíz** con solo `"test": { "runner": "Microsoft.Testing.Platform" }`, sin fijar el SDK. Va en la raíz porque `dotnet` lo busca desde el directorio de trabajo, y los comandos se lanzan desde la raíz.
3. **Fixtures:**
   - `IClassFixture<ApiFactory>` pasa a `[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]` en la clase. El constructor primario `(ApiFactory factory)` no cambia.
   - `ApiFactory` cambia `IAsyncLifetime` por `IAsyncInitializer`. La liberación la hace `WebApplicationFactory.DisposeAsync`.
   - Los contenedores compartidos (`Lazy` estáticos) no cambian: ya equivalen a `PerTestSession`, y también los usan las fábricas que crean las pruebas con `new ApiFactory()`.
4. **Paralelismo como el de xUnit:**
   - `[NotInParallel(nameof(<Clase>))]` en las 32 clases: en serie dentro de cada clase y en paralelo entre clases.
   - `[assembly: ParallelLimiter<ProcessorCountLimit>]`, con un límite de `Environment.ProcessorCount` pruebas a la vez, como el `maxParallelThreads` por defecto de xUnit.
   - **Tandas:** `[ParallelGroup]` en las 18 clases con fixture, con 6 clases como máximo por tanda, compuestas según la duración de la línea base. Sin tandas, TUnit intercala las clases y mantiene vivas casi todas las `ApiFactory` durante casi toda la suite (medido por el `supervisor` y reproducido en un proyecto desechable), y bajar el límite no lo evita. Con tandas, nunca hay más de 6 fábricas de clase vivas, a cambio de algo más de duración. Se valida en T-07 y T-13. Si la suite tarda más de 1,5 veces lo que tarda hoy, el usuario elige la contingencia: tandas de 6 o aceptar el intercalado. **Decisión (2026-12-11):** con tandas de 4 la media fue 1,76 veces la línea base; el usuario eligió la contingencia 1 (tandas de 6, 3 tandas) y, tras medir 97,7 s (1,55 veces los 63 s de xUnit), la aceptó como diferencia asumida: los 3 s por encima del umbral de 1,5 caben en la dispersión entre ejecuciones (unos 10 s). Rige ahora: tandas de 6, como mucho 6 fábricas de clase vivas y pico total de 9 en T1 y T2 (medido: 8 en T1, 9 en T2, 6 en T3).
   - Sin `[Retry]` ni `[Timeout]`.
5. **Migración en un solo incremento.** xUnit 2 y TUnit no pueden ejecutarse juntos con `dotnet test` en .NET 10 (ver plan.md). Dentro del incremento se trabaja por lotes: los archivos que aún no se han convertido se excluyen temporalmente con `<Compile Remove>`. El incremento solo se cierra cuando no queda ninguna exclusión.
6. **Línea base en un incremento propio** y sin cambios de código: la lista normalizada de casos de xUnit se guarda en `casos-xunit.txt`, en esta carpeta, antes de tocar nada.
7. **Reglas de conversión de aserciones** (RF-06): las colecciones ordenadas se comparan con `IsEquivalentTo(..., CollectionOrdering.Matching)`, nunca con el orden libre por defecto, y no se suprime ningún analizador.
8. **No se usa el corrector automático de TUnit para xUnit** (diagnóstico `TUXU0001`). Su resultado no está verificado, y la conversión manual por reglas se puede revisar lote a lote.
9. **CI:** los comandos de `.github/workflows/ci.yml:36-38` no cambian, porque el `checkout` incluye el `global.json`. Solo se actualiza el comentario del paso de pruebas. No se añade `--minimum-expected-tests`.
10. **Documentación:** se actualizan `AGENTS.md:85` y la sección «Pruebas» del README (`README.md:142-148`).
11. **Versiones:** se vuelven a comprobar en nuget.org al empezar (T-01). Si hay una 1.x estable posterior con licencia MIT, se usa y el piloto (T-07) la valida. Resuelto en T-01: se usa la 1.91.0 (ver la nota de versión).

    **Nota de versión (T-01, 2026-12-11):** el usuario eligió la **1.91.0**. Los spikes del `planificador` y del `supervisor` se hicieron con la 1.90.6, y el piloto T-07 valida la 1.91.0. Las notas de la 1.91.0 (v1.91.0 en GitHub, thomhurst/TUnit) no traen cambios incompatibles con este plan: solo correcciones de aserciones y de generadores, una poda de la detección por filtro de nodos y cambios de CI y dependencias. No hay cambios anunciados en `ClassDataSource`, `ParallelGroup`, `NotInParallel`, `ParallelLimiter`, `IAsyncInitializer` ni en los analizadores.

## Preguntas abiertas (resueltas)

Todas resueltas por el usuario el 2026-12-11:

| Pregunta | Resolución |
|---|---|
| ¿`TUnit.Engine` y `TUnit.Assertions`, o el metapaquete `TUnit`? | Los dos paquetes, sin el metapaquete |
| ¿Paralelismo limitado al número de núcleos, o el de TUnit (2 × núcleos)? | Limitado al número de núcleos |
| ¿Usar el corrector `TUXU0001`? | No: conversión manual por reglas |
| ¿`--minimum-expected-tests` en CI? | No |
| ¿Versionar `casos-xunit.txt` y `casos-tunit.txt`? | Sí, en esta carpeta |
| ¿Commit del incremento 1 del plan 003 antes de empezar? | Sí; hecho (`eed0350`) |
| ¿Tandas de 4 clases o aceptar el intercalado? | Inicialmente tandas de 4 con `[ParallelGroup]`. Con tandas de 4 la media fue 1,76 veces; el usuario eligió la contingencia 1 (2026-12-11) y aceptó las **tandas de 6** (3 tandas, como mucho 6 fábricas de clase vivas, pico total 9 en T1 y T2) con 1,55 veces |
| ¿Medir la cobertura en porcentaje? | Sin umbral por ahora; solo rige RF-09 |

## Principios

- **Mismos casos, mismo rigor.** Ninguna aserción se debilita. Si hay duda, se elige el equivalente más estricto.
- Producción intacta: solo cambian `api/tests`, el `global.json` nuevo y la documentación.
- Dependencias mínimas y con licencia libre (AGENTS.md, «Convenciones»).
- Primero se reproduce el aislamiento de xUnit; la velocidad se optimiza, si acaso, en otro plan.
- Sin `Skip`, sin `Retry` y sin suprimir analizadores ni avisos sin el permiso del usuario.
- Datos ficticios. Las listas de casos que se guardan no llevan nombres de equipo, de usuario ni rutas locales (AGENTS.md, «Credenciales y PII»).

## Fuera de alcance

- Pruebas de `web/` (Vitest y Playwright) y de `desktop/` (Rust).
- Pruebas nuevas o refactorizaciones de las existentes más allá de la conversión mecánica. Por ejemplo, no se cambian nombres de métodos. **Única excepción permitida:** unificar en `Support/FixedTime.cs` los dos relojes fijos privados que hoy están duplicados, `FixedTime` (`HubTests.cs:307`) y `FrozenTime` (`ValidationContractTests.cs:845`), conservando el comportamiento (`GetUtcNow()` devuelve el instante dado).
- Completar en las pruebas existentes las categorías de RF-09 que falten: los huecos solo se anotan como deuda.
- Medir la cobertura en porcentaje. Es una propuesta y una pregunta abierta en plan.md, no un requisito.
- Librerías de mocks (NSubstitute, Moq…).
- Optimizar el tiempo de ejecución (más paralelismo o fábricas compartidas por sesión).
- Cambios en `api/src`, `infra/`, `web/`, `desktop/` o `api/Dockerfile`.
- Reescribir el plan 003: solo se le añade una nota.
- xUnit v3 u otros frameworks.

## Referencias

- Planes de referencia de estilo: `.claude/plans/003-vertical-slices-api/` y `.claude/plans/002-perfil-y-cuenta/`.
- Convenciones, comandos y política de credenciales y PII: `AGENTS.md`.
- Arquitectura y fases: `plan-arquitectura-y-fases.md` (no dice nada de pruebas .NET).
- Fuentes de las versiones (consultadas al redactar el plan): los `.nuspec` y el contenido de los paquetes en nuget.org (`TUnit`, `TUnit.Engine`, `TUnit.Assertions` y `TUnit.Core` 1.90.6, y después 1.91.0; `Microsoft.Testing.Platform` y `.MSBuild` 2.5.3; `Microsoft.Testing.Extensions.CodeCoverage` 18.12.0) y un proyecto desechable compilado y ejecutado con el SDK 10.0.403 local (detalle en [plan.md](plan.md)).
