# Perfil de usuario y cuenta: intención

Documentos relacionados: [specs.md](specs.md) · [plan.md](plan.md) · [tasks.md](tasks.md)

## Contexto

Esta documentación (intención, requisitos, diseño técnico y tareas) guía una implementación posterior. Escribir estos cuatro documentos no implementa nada. La carpeta se llama `002-perfil-y-cuenta` (numerada como `001-rediseno-visual`) y va en ASCII.

Petición original del usuario:

> «hace falta una vista para ver el perfil del usuario y que pueda actualizar su información, un menú con las distintas configuraciones que se pueden realizar y algún danger zone para borrar la cuenta»

## Problema

- El avatar del rail (`web/src/pages/AppLayout.tsx:115-131`, `.rail-user`) no hace nada al pulsarlo.
- La API solo expone `GET /api/me`: no hay forma de editar el perfil ni de borrar la cuenta.
- Los ajustes de escritorio aparecen, por error, en los ajustes de **servidor** (`web/src/pages/SettingsPage.tsx:372`, `{isDesktop() && <DesktopSection />}`).

## Objetivo

Una página «Configuración de usuario» con menú lateral y estas secciones: **Mi cuenta, Voz y audio, Escritorio, Notificaciones, Sesiones y Zona de peligro**. Desde ella el usuario edita su perfil (nombre visible, correo, contraseña y avatar de imagen), gestiona sus sesiones y puede borrar su cuenta. El avatar se muestra en todos los sitios donde hoy aparece la inicial.

## Resultado esperado

- Nuevos endpoints de cuenta y avatar en `api/`, con invalidación del JWT de 15 min al cambiar la contraseña, cerrar todas las sesiones o borrar la cuenta.
- Página de configuración en `web/` con rutas `/settings/*`.
- Las suites de .NET, Vitest y Playwright en verde, con una e2e nueva (`perfil.spec.ts`) y sin romper las existentes.

## Decisiones del usuario

1. **Borrar la cuenta anonimiza la fila.** Las FK `Restrict` de mensajes, adjuntos, invitaciones y moderación obligan a conservarla. Los mensajes conservan el autor, que pasa a llamarse «Usuario eliminado».
2. **Si el usuario es Owner de algún servidor, el borrado se bloquea** (409 con la lista de servidores). No hay transferencia de propiedad.
3. **Editable:** nombre visible, contraseña, correo y avatar (imagen).
4. **Secciones:** Mi cuenta, Voz y audio, Escritorio, Notificaciones, Sesiones y Zona de peligro.

## Decisiones por defecto

Propuestas por el plan; se cambian si no encajan.

- El enlace y la página se llaman **«Configuración de usuario»**. No pueden contener «Ajustes», porque `web/e2e/flujos.spec.ts:29` y `web/e2e/capturas.spec.ts:53` buscan el enlace «Ajustes» por subcadena (`getByRole("link", { name: "Ajustes" })`).
- Para borrar la cuenta hay que escribir `ELIMINAR` y la contraseña.
- El botón «Activar notificaciones de menciones» de `web/src/pages/ServerView.tsx:246-250` se mantiene; la sección Notificaciones se añade además.

## Principios

- Reutilizar lo que existe: `TokenService`, `ValidationErrors.Name`, el patrón de `Leave` en `MemberEndpoints.cs`, `ObjectDeletionQueue`, `PublishPresenceAsync`, `Field`, `Alert`, `ConfirmDialog` y las clases `.settings` y `.danger-zone`.
- Sin dependencias nuevas (NuGet ni npm). La CSP no cambia.
- Conservar el contrato de pruebas e2e (RNF-04 de [specs.md](specs.md)).
- Privacidad: no se registran correos, contraseñas ni tokens; los usuarios se identifican por su ID (ver `AGENTS.md`, «Credenciales y PII»).
- Datos ficticios en pruebas y documentación (`usuario@example.com`).

## Fuera de alcance

- Transferencia de propiedad de un servidor.
- Verificación del correo por email (el cambio de correo es inmediato, protegido por la contraseña actual).
- Recuperación de contraseña («he olvidado mi contraseña»).
- Cámara y cualquier otra función de voz o vídeo nueva.
- Borrado físico de la fila del usuario (se anonimiza).
- Avatares animados o SVG (GIF y SVG se rechazan).
- Cambios en `desktop/` más allá de su README, y cambios en la CSP o en `infra/`.
- Tema claro y personalización visual del perfil (banner, estado personalizado, biografía).

## Referencias

- Plan hermano: `.claude/plans/001-rediseno-visual/` (formato y convenciones).
- Arquitectura y fases: `plan-arquitectura-y-fases.md` (raíz del repositorio).
- Convenciones, comandos y política de credenciales/PII: `AGENTS.md`.
