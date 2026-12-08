# Rediseño visual de `web/`: plan técnico

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [tasks.md](tasks.md)

Las rutas son relativas a `web/` salvo que se indique otra cosa.

## Hechos del código que condicionan el diseño

- Hay un único `src/styles.css` global (302 líneas) con los tokens en `:root` (líneas 1-18). No hay CSS modules, Tailwind ni `style={}`. Los iconos SVG de estado están a mano en `src/voice/icons.tsx`.
- La CSP está en `infra/Caddyfile:75` (copiada en `infra/PRODUCCION.md:250-251`): `default-src 'self'; style-src 'self'`. Las fuentes servidas desde el mismo origen la cumplen sin cambios.
- Layout: `src/pages/AppLayout.tsx` (`.app` = rail + `.app-main` con `Outlet` y `VoicePanel` global) y `src/pages/ServerView.tsx` (`aside.sidebar` «Canales», `main.content`, `aside.members-panel` «Miembros»).
- `VoicePanel` es global (también en Inicio y Ajustes), pero la tarjeta vive en la barra lateral, que solo existe en `ServerView`.
- Las e2e dependen de landmarks, nombres accesibles, test IDs y algunas clases (lista en RNF-02 de [specs.md](specs.md)). Riesgo concreto: `e2e/voz.spec.ts:117,154` esperan `getByRole("img")` con `toHaveCount(0)` en la fila del participante.
- `e2e/sesion.spec.ts:8` espera que `.rail-user` contenga el nombre visible (hoy por el texto oculto «Sesión de …»).
- `e2e/chat.spec.ts:127` y `e2e/moderacion.spec.ts:133,163,171` usan `complementary "Miembros"`: con el cajón cerrado por defecto hay que abrirlo antes en esas pruebas. `e2e/miembros.spec.ts` usa `region "Miembros"` de la página de Ajustes, que no cambia.
- `e2e/pantalla.spec.ts:217` espera el texto «Nadie está compartiendo pantalla» en la vista de transmisiones (`StreamStage.tsx:64`): el estado vacío nuevo debe conservarlo.
- Hoy `VoiceParticipants` devuelve `null` si no hay participantes; el texto «Sala vacía · toca para entrar» debe pintarse fuera, en `ServerView`.
- El botón de entrada de la sala de voz (`ServerView.tsx:77-81`) es hoy hermano de `VoiceParticipants` dentro de `div.voice-channel`; el nombre accesible «Canal de voz X» sale del texto oculto `visually-hidden`.
- `Composer.tsx` ya tiene una ref interna al textarea (`textarea`, línea 206 en el JSX) y el borrador en estado local.

## 1. Enfoque

El CSS sigue siendo global en `src/styles.css`, reorganizado por secciones (tokens, base, rail, sidebar, voz, chat, compositor, miembros, stage, diálogos, responsive), sin tecnología nueva. Se escribe JSX nuevo solo donde cambia la estructura.

## 2. Fuentes

- Archivos woff2 en `src/assets/fonts/`:
  - Bricolage Grotesque variable con ejes `opsz` y `wght`, subconjuntos latin y latin-ext.
  - JetBrains Mono 400 y 600, latin y latin-ext.
- Junto a ellos, `OFL-BricolageGrotesque.txt` y `OFL-JetBrainsMono.txt`.
- Origen: repositorio `google/fonts` (OFL) o los archivos publicados de Fontsource. Se anota la URL y la versión en un `README.md` de la carpeta. Se descargan solo los archivos; no se instala ningún paquete npm.
- `@font-face` con `url()` relativa: Vite añade el hash y los sirve desde `'self'`, así que la CSP no cambia.
- Se aplica `font-variant-numeric: tabular-nums` en los contadores mono.

## 3. Iconos

- Nuevo `src/components/icons.tsx` con SVG decorativos (`aria-hidden="true"`, `focusable="false"`, `stroke="currentColor"`): engranaje, salir, micrófono, auriculares, pantalla, colgar, altavoz, enviar (flecha arriba) y cerrar.
- Se copian los trazados del mockup.
- Los iconos de estado con `role="img"` de `src/voice/icons.tsx` no cambian.

## 4. Dock de voz con portal

- Contexto nuevo `VoiceDockContext` (en `src/voice/VoiceDock.tsx`) dentro de `AppLayout`, con `target: HTMLElement | null` y `setTarget`.
- `ServerView` pinta `<div className="voice-dock-slot" ref={setTarget}/>` al pie del `aside.sidebar`, antes del perfil.
- `VoicePanel` usa `createPortal` al destino si existe y, si no, se pinta en `.app-main` como hoy.
- Remontar la UI del panel es inocuo: la conexión vive en `VoiceContext` y `controller.ts`.
- Se revisa la regla `.app:has(.voice-panel) .connection-status` (`styles.css:283`) para ambos casos (con y sin portal).
- Garantía: `region "Conexión de voz"` aparece una sola vez porque el portal mueve el nodo, no lo duplica.

## 5. Barra lateral

- `ServerView.tsx`: cabecera con métricas, textos de grupo, `ChannelRow` y `VoiceChannelButton`.
- La tarjeta de sala pasa a `<div class="voice-room">` con un botón de cabecera (el que entra en la sala) y `VoiceParticipants` dentro.
- `VoiceParticipants.tsx`: estado textual, ecualizador (componente `SpeakingBars`, solo CSS con `@keyframes eq`, `aria-hidden`) y anillo (la clase `speaking` del avatar ya existe).
- El texto «Sala vacía · toca para entrar» se pinta en `ServerView` cuando `participantsOf(states, channel.id)` está vacío, porque hoy `VoiceParticipants` devuelve `null`.

## 6. Perfil

Componente `SidebarProfile` en `ServerView.tsx` (o en `components/`) con el usuario de `useAuth()` y su rol de `server.role`, con el texto de `ROLE_LABEL`. Presencia: en línea si el socket está conectado (`status` del realtime) o, simplemente, el punto `--ok`.

## 7. Miembros

- Funciones puras en `src/chat/members.ts`: `normalize` (minúsculas y sin diacríticos con `NFD`) y `groupMembers(members, query)`, que devuelve `{ online, offline }` con el orden actual (`sortMembers`).
- Componente `MembersDrawer`, que extrae `MemberList` de `ServerView.tsx` a `src/pages/MembersDrawer.tsx`.
- Hook `useMembersOpen()` sobre `localStorage`, envuelto en `try`, como `src/voice/devices.ts`.
- El botón de la cabecera vive en `ServerView`.
- Layout: `.server-view` pasa a una rejilla `272px minmax(0,1fr) auto` (hoy `15rem 1fr 14rem`, `styles.css:105`). El rail pasa a 76 px en `.app` (hoy `4.5rem 1fr`, `styles.css:83`), de modo que el conjunto equivale a la rejilla del mockup `76px 272px minmax(0,1fr) auto`.
- Tokens auxiliares del mockup (ver RF-01): `--border-dashed #3a3a44`, `--text-avatar-idle #c9c9d3`, `--text-faint #6c6c78`, `--border-subtle #2a2a31`, `--text-message #d7d7de`, `--surface-hover #2b2b33`, `--bg-segmented #151519`.
- Por debajo de 60rem el cajón es `position: absolute` a la derecha con sombra.

## 8. Chat

- `ChatChannel.tsx`: el estado vacío sustituye a «Principio de #» cuando no hay filas y el historial está completo; se mantiene el separador «Principio de» (línea 259) cuando sí hay mensajes.
- `Composer.tsx` expone `forwardRef`/`useImperativeHandle` con `fill(text)`, que pone el borrador, enfoca y coloca el cursor al final. React 19 permite `ref` como prop: se sigue el estilo que ya use el proyecto.
- `MessageItem.tsx`: avatar con la inicial del autor.

## 9. Archivos afectados

- `src/styles.css`: tokens, `@font-face` y reorganización por secciones.
- `src/pages/AppLayout.tsx`: rail (logo, Salir de icono) y proveedor del contexto del dock.
- `src/pages/ServerView.tsx`: cabecera, grupos, tarjeta de sala, ranura del dock, perfil, botón de miembros.
- `src/pages/MembersDrawer.tsx` (nuevo): cajón de miembros.
- `src/chat/members.ts`: `normalize` y `groupMembers`.
- `src/chat/ChatChannel.tsx`: estado vacío con sugerencias.
- `src/chat/Composer.tsx`: `fill()`, contenedor, botón Enviar de icono, ayuda mono.
- `src/chat/MessageItem.tsx`: avatar y tipografía.
- `src/voice/VoicePanel.tsx`: portal y tarjeta lima.
- `src/voice/VoiceParticipants.tsx`: estado textual, `SpeakingBars`, anillo.
- `src/voice/VoiceDock.tsx` (nuevo): `VoiceDockContext`.
- `src/voice/StreamStage.tsx`: tokens y estado vacío.
- `src/components/icons.tsx` (nuevo): iconos decorativos.
- `src/assets/fonts/*` (nuevo): woff2, licencias OFL y `README.md`.
- `e2e/support.ts`, `e2e/chat.spec.ts`, `e2e/moderacion.spec.ts`: `abrirMiembros(page)` y su uso.
- Pruebas nuevas: `src/chat/members.test.ts`, `src/pages/MembersDrawer.test.tsx` y pruebas de `Composer`/`ChatChannel` (sugerencias), más la del portal del dock.

## 10. Pruebas

- Vitest nuevas: agrupar y filtrar, persistencia del cajón, sugerencias que rellenan sin enviar y el portal del dock (con destino y sin él).
- E2E: suite completa contra el compose local (ver `AGENTS.md`: `AUTH_COOKIE_SECURE=false` y `RATE_LIMITING_ENABLED=false` solo en local).
- Visual: comparación manual con el mockup a 1440x900 y 1024x768, con capturas desde `e2e/capturas.spec.ts` al directorio temporal de la sesión. Para la app Tauri, no inyectar teclas ni abrir el navegador del usuario.

## 11. Riesgos y mitigación

- Romper selectores: la tabla de RNF-02 es una lista de comprobación del supervisor.
- `role=img` accidental en la fila de voz: el ecualizador es `aria-hidden`.
- Dock en portal con foco perdido al cambiar de ruta: aceptable; se documenta.
- Contraste de `--dim`: se ajusta si no llega a AA.
- Tamaño de las fuentes (~200 KB): solo subconjuntos latin y latin-ext.
- Variable font sin `opsz` en WebView2: probarlo en Tauri.
- Desmontar el cajón: la lista se recalcula; es barato con el número de miembros de una comunidad privada.
- Texto de estado vacío de transmisiones: cambiarlo rompería `pantalla.spec.ts:217`; se conserva.

## 12. Orden de entrega

Cuatro incrementos revisables, cada uno con build, lint, test y e2e en verde:

- (A) Tokens, fuentes, iconos y rail.
- (B) Barra lateral, sala de voz, perfil y dock.
- (C) Cabecera, cajón de miembros y chat (estado vacío, compositor, mensajes).
- (D) Transmisiones, resto de pantallas, responsive y repaso de accesibilidad.
