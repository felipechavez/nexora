# Rediseño visual de `web/`: especificaciones

Documentos relacionados: [intent.md](intent.md) · [plan.md](plan.md) · [tasks.md](tasks.md)

Cada requisito tiene un identificador, una descripción y criterios de aceptación (CA) comprobables. Donde aplica se usa la forma Dado/Cuando/Entonces. Las rutas son relativas a `web/` salvo que se indique otra cosa.

## Requisitos funcionales

### RF-01 Tokens y tipografía

La paleta de `:root` en `src/styles.css` se sustituye por la del mockup, con nombres semánticos:

- Fondos y superficies: `--bg-rail #111114`, `--bg-sidebar #18181c`, `--bg-main #1d1d22`, `--surface-1 #232329`, `--surface-2 #26262d`, `--surface-3 #2e2e36`, `--surface-4 #303038`.
- Bordes: `--border #26262d`, `--border-strong #33333c`.
- Texto: `--text #ececf1`, `--muted #9a9aa6`, `--dim #868692` (el mockup usa `#7c7c88`; se ajustó por contraste AA en T-24: 4,30:1 sobre `--bg-sidebar` no llegaba a 4,5:1).
- Acento: `--accent #c6f36b`, `--accent-hover #e3ffb0`, `--accent-contrast #111114`.
- Colores auxiliares del mockup: `--border-dashed #3a3a44` (borde discontinuo del «+» e inactivos), `--text-avatar-idle #c9c9d3` (texto de avatar inactivo), `--text-faint #6c6c78` (texto apagado del compositor y del botón deshabilitado), `--border-subtle #2a2a31` (bordes de cabecera e input), `--text-message #d7d7de` (texto del mensaje), `--surface-hover #2b2b33` (hover del botón de ajustes) y `--bg-segmented #151519` (fondo del control segmentado). Verificados en el mockup con grep.
- Estados: `--danger #ff6b5e`, `--ok #6be3a4`, `--owner #f3c46b`, `--avatar #8b7bff`.
- Formas: radios `--r-sm 10px`, `--r-md 12px`, `--r-lg 16px`, `--r-xl 20px`, `--r-pill 999px`.

Los colores sueltos (`#ffd166`, `#fff`/`#000`, `rgba`) pasan a tokens.

Fuentes: `--font-sans` es Bricolage Grotesque (variable, 400/600/800) y `--font-mono` es JetBrains Mono (400/600). Se declaran con `@font-face` y `font-display: swap` desde archivos locales.

**Criterios de aceptación**

- Dado el cliente cargado, cuando se abre la pestaña Red, entonces no se pide ninguna fuente a un dominio externo.
- Dado el cliente servido con la CSP de producción, cuando se abre la consola, entonces no hay errores de CSP.
- Un `grep` de `#[0-9a-f]{3,6}` en `src/styles.css` fuera del bloque `:root` no devuelve resultados, salvo excepciones justificadas por escrito en el propio CSS.

### RF-02 Barra de servidores (rail)

- El logo rombo con «n» y la etiqueta mono «NEXORA» sustituyen a la «N» y son el enlace «Inicio» (mismo `aria-label`).
- Ancho del rail: 76 px. Hoy `src/styles.css:83` define `.app { grid-template-columns: 4.5rem 1fr }`; pasa a 76 px (el mockup usa `grid-template-columns: 76px 272px minmax(0,1fr) auto` para rail, barra lateral, chat y cajón).
- Los servidores miden 48 px: círculo cuando está inactivo y cuadrado redondeado lima con texto oscuro cuando está activo, con transición de radio. La insignia de menciones sigue igual (`server-mention-badge`).
- El «+» tiene borde discontinuo y conserva el `aria-label` «Crear servidor».
- Al pie, `.rail-user` conserva el texto oculto «Sesión de {nombre}». «Salir» pasa a ser un botón de icono con `aria-label="Salir"` y `title`.

**Criterios de aceptación**

- `e2e/sesion.spec.ts` pasa (comprueba que `.rail-user` contiene el nombre visible y pulsa el botón «Salir»).
- Las pruebas de Vitest de `src/auth/AuthContext.test.tsx` que buscan «Salir» pasan. Usan un botón propio de la prueba, por lo que no dependen del rail.

### RF-03 Barra lateral

- Cabecera:
  - `h1` con el nombre del servidor (22 px, peso 800).
  - Debajo, línea mono «{n} miembros · {m} en línea», calculada a partir de los miembros cargados.
  - «Ajustes» pasa a ser un enlace de icono engranaje con `aria-label="Ajustes"`.
- Grupos: el texto visible de las cabeceras es «CANALES» y «SALAS DE VOZ» (mono, mayúsculas por CSS). Se mantienen `section[aria-label="Canales de texto|voz"]` y el botón «+» con `aria-label` «Crear canal de texto|voz».
- Canal de texto: «#» lima mono, nombre en peso 600 y contador mono a la derecha (`unread-count`). Siguen la insignia `mention-badge`, el estado `.active`/`.unread` y las acciones Renombrar/Borrar al pasar el ratón o con foco.

**Criterios de aceptación**

- `e2e/canales.spec.ts` y `e2e/flujos.spec.ts` pasan.
- Dado un servidor con 3 miembros cargados y 1 en línea, entonces la cabecera muestra «3 miembros · 1 en línea».
- Dado un canal con mensajes sin leer, entonces `unread-count` aparece a la derecha del nombre con tipografía mono.

### RF-04 Sala de voz como tarjeta

- Cada canal de voz es una tarjeta redondeada. Su cabecera es el botón que entra en la sala: conserva el nombre accesible «Canal de voz X» e incluye icono de altavoz, nombre, candado E2EE y número de participantes en mono.
- Con la propia sesión dentro, la tarjeta se resalta con fondo `#1f2119` y borde `#3d4a22` (declarados como tokens o variables locales).
- Participantes:
  - Avatar de 34 px con anillo lima mientras habla (`data-speaking`).
  - Nombre y estado en mono: «hablando», «silenciado», «ensordecido», «en directo» o «conectado». El estado «conectado» es decisión propia: el mockup no lo tiene y solo usa «hablando», «silenciado», «ensordecido» y «en directo».
  - Ecualizador animado de 4 barras solo mientras habla.
  - Siguen los iconos, test IDs, «Ver» y controles de moderación.
- Sin participantes, aparece el texto «Sala vacía · toca para entrar».
- Restricciones:
  - No hay botones anidados: la tarjeta no es un botón, solo su cabecera.
  - El ecualizador y el estado textual son `aria-hidden` y no tienen `role="img"`.

**Criterios de aceptación**

- `e2e/voz.spec.ts` pasa, incluido `getByRole("img")` con cuenta 0 en la fila del participante sin silencio (líneas 117 y 154).
- Con `prefers-reduced-motion: reduce` el ecualizador no se anima.
- Dado un canal de voz sin participantes, entonces se ve «Sala vacía · toca para entrar».
- Dado un participante hablando, entonces su `li[data-testid="voice-participant"]` tiene `data-speaking="true"`, anillo lima y 4 barras visibles.

### RF-05 Tarjeta de voz (dock)

- Con sesión de voz y estando en un servidor, `VoicePanel` aparece como tarjeta lima al pie de la barra lateral. Fuera de un servidor (Inicio, Ajustes) se muestra con el mismo estilo al pie de `.app-main`.
- Contenido:
  - Punto, estado («Conectado», etc., `.voice-status` con `role="status"` y `data-status`) y «Sala · Servidor» en mono.
  - Rejilla de 4 botones de icono: Silenciar/Activar micrófono, Ensordecer, Compartir pantalla/Dejar de compartir y Desconectar. Conservan los mismos `aria-label`, `aria-pressed`, `disabled` y `title`.
  - Estado activo: silenciar y ensordecer usan fondo `--danger`; compartir usa fondo oscuro con icono lima.
- Debajo:
  - «Ver transmisiones (n)» como botón de texto.
  - `details` «Dispositivos de audio» con los mismos labels.
  - Avisos (E2EE, servidor, pantalla, PTT, audio bloqueado) legibles sobre lima: texto oscuro y fichas oscuras para alertas.
- Desconectado: «Volver a entrar» y «Cerrar».
- La tarjeta tiene altura máxima y desplazamiento propio. La lista de canales sigue desplazándose.

**Criterios de aceptación**

- `region "Conexión de voz"` existe exactamente una vez en cualquier ruta.
- `e2e/voz.spec.ts`, `e2e/pantalla.spec.ts`, `e2e/e2ee.spec.ts` y `e2e/moderacion.spec.ts` pasan.
- Dado un usuario en una llamada, cuando cambia de servidor o va a Ajustes, entonces la llamada no se corta.
- Prueba de Vitest del portal: con destino registrado el panel se pinta en la ranura; sin destino se pinta en `.app-main`.

### RF-06 Perfil al pie de la barra lateral

- Muestra el avatar con punto de presencia, el nombre visible y el rol en este servidor. El color `--owner` solo se usa para Propietario.
- El texto del rol sale de `src/pages/labels.ts` (`ROLE_LABEL`).

**Criterios de aceptación**

- Dado un propietario, entonces ve su nombre y «Propietario» en color `--owner`; dado un miembro, ve «Miembro» sin ese color.

### RF-07 Cabecera del canal

- `h2` con «#» lima mono y nombre a 22 px/800. Se mantienen los textos «Transmisiones» y «Sin canales de texto».
- Pestañas como control segmentado. Se mantienen `group "Vista principal"`, «Chat» y «Transmisiones (n)» con `aria-pressed`, visibles solo con llamada activa en este servidor.
- A la derecha, el botón de miembros:
  - Pila de hasta 3 avatares (en línea primero) y el número total.
  - `aria-label="Mostrar miembros (n)"` / «Ocultar miembros (n)», `aria-expanded` y `aria-controls`.
  - Borde lima cuando el cajón está abierto.

**Criterios de aceptación**

- Dado el cajón cerrado, entonces el botón tiene `aria-expanded="false"` y la etiqueta «Mostrar miembros (n)»; al pulsarlo pasa a `true` y «Ocultar miembros (n)».
- `aria-controls` apunta al id del `aside` del cajón.
- Sin llamada activa, el control segmentado no aparece.

### RF-08 Mensajes y estado vacío

- Mensajes: avatar circular de 38 px con la inicial, autor en peso 600, hora mono y texto a 16 px/1,5. Se conservan los mensajes agrupados, separadores de día (mono), mensajes pendientes o fallidos, «Mensajes nuevos», «escribiendo…», acciones y `.mention-me`.
- «Principio de #canal» (hoy en `ChatChannel.tsx:259`): etiqueta mono en mayúsculas por CSS; el texto del DOM no cambia.
- Estado vacío, cuando el historial está completo y no hay mensajes:
  - Cuadro lima de 64 px con «#».
  - Título «Aquí empieza #canal», con `clamp(36px,5vw,56px)`. Es un párrafo o un `h3`, **nunca `h1`**.
  - Texto: «Un canal limpio. Rompe el hielo y marca el tono de la conversación.»
  - Tres botones de sugerencia: «¡Hola a todos!», «Presentaos aquí» y «Normas del servidor».
- Al pulsar una sugerencia, su texto se pone en el compositor, recibe el foco y **no se envía**.

**Criterios de aceptación**

- Prueba de Vitest que pulsa una sugerencia, comprueba que el textarea contiene el texto y que no se llamó al envío.
- Dado un canal con mensajes, entonces no se muestra el estado vacío y sí el separador «Principio de #canal».
- Hay un único `h1` en la página (el del servidor).

### RF-09 Compositor

- Contenedor redondeado (`--surface-2`, radio 18 px) con:
  - Adjuntar «+» de 40 px, que sigue siendo un `label` con el texto oculto «Adjuntar archivos» y `file-input`.
  - El textarea, con el mismo `aria-label` «Mensaje en X» y placeholder.
  - Enviar como botón de icono (flecha arriba) con `aria-label="Enviar"`: lima si hay texto, apagado si `disabled`.
- Ayuda en mono: «Enter envía · Shift+Enter nueva línea». Se mantiene el contador.
- Sin cambios en arrastrar y soltar, borradores de adjuntos ni el autocompletado de menciones (`listbox "Miembros"`).

**Criterios de aceptación**

- `e2e/chat.spec.ts` pasa (envío, adjuntos, menciones).
- Dado un textarea vacío, entonces «Enviar» está apagado y `disabled`; con texto, lima y habilitado.

### RF-10 Cajón de miembros

- `aside[aria-label="Miembros"]` solo está en el DOM cuando está abierto.
  - Cerrado por defecto.
  - El estado se guarda en `localStorage` (clave con el mismo estilo que `src/voice/devices.ts`).
  - Se cierra con «×» (`aria-label="Cerrar miembros"`) y con Escape cuando el foco está dentro.
- Cabecera `h2` «Miembros (n)».
- Buscador `input type="search"` con `aria-label="Buscar miembros"`. Filtra por nombre sin distinguir mayúsculas ni acentos.
- Grupos «EN LÍNEA — n» y «DESCONECTADOS — n». Se ocultan si están vacíos y, sin resultados, se muestra «Nadie coincide con la búsqueda».
- Fila:
  - Avatar de 30 px: violeta si está en línea; gris con opacidad 0,6 si no.
  - Punto de presencia con `role="img"` «En línea»/«Desconectado».
  - Nombre con elipsis y rol en mono (color `--owner` para Propietario).
  - «Expulsar»/«Vetar» al pasar el ratón o con foco.
- Por debajo de 60rem el cajón se superpone al chat (posición absoluta a la derecha, con sombra) en lugar de ocultarse.

**Criterios de aceptación**

- Vitest de la función pura de agrupar y filtrar.
- Vitest de la persistencia (abrir, recargar el hook y comprobar que se recuerda; `localStorage` no disponible no rompe).
- `e2e/chat.spec.ts` y `e2e/moderacion.spec.ts` pasan tras abrir el cajón con `abrirMiembros(page)`.
- Dado un cajón abierto con el foco dentro, cuando se pulsa Escape, entonces se cierra y el foco vuelve al botón de miembros de la cabecera.

### RF-11 Transmisiones

- `StreamStage` adopta los tokens (toolbar, lista, `live-badge`).
- Estado vacío con el mismo patrón visual que RF-08. Debe conservar el texto «Nadie está compartiendo pantalla ahora mismo.» (lo comprueba `e2e/pantalla.spec.ts:217` con `toContainText("Nadie está compartiendo pantalla")`). Puede añadirse debajo la frase «Cuando alguien comparta pantalla en una sala de voz, aparecerá aquí.».
- Se conservan todos los nombres accesibles y test IDs.

**Criterios de aceptación**

- `e2e/pantalla.spec.ts` pasa sin cambios.
- Dado que nadie transmite, entonces el estado vacío se ve con el mismo patrón visual que el del canal.

### RF-12 Resto de pantallas

- Ajustes, Auth, Inicio, diálogos (`Modal`), avisos (`.notice`, `update-notice`, `connection-status`) y splash heredan tokens, fuentes y radios. Los botones primarios son lima con texto oscuro; `.danger` usa `--danger`.
- Sin cambios de estructura.

**Criterios de aceptación**

- `e2e/miembros.spec.ts`, `e2e/invitaciones.spec.ts` y `e2e/sesion.spec.ts` pasan sin cambios.
- Revisión visual: ninguna de esas pantallas conserva la paleta antigua (`#7c8cff`, `#1a1b1e`).

## Requisitos no funcionales

### RNF-01 Accesibilidad

- Contraste AA del texto normal sobre cada fondo: comprobar `--dim` sobre `--bg-sidebar` y el texto oscuro sobre lima.
- `:focus-visible` con contorno lima de 2 px.
- Todo botón de icono tiene nombre accesible y `title`.
- `prefers-reduced-motion` desactiva animaciones y transiciones.

**Criterios de aceptación**

- Relación de contraste >= 4,5:1 para texto normal (>= 3:1 para texto grande) medida y anotada para cada par; si `--dim` no llega, se ajusta el token.
- Dado el recorrido completo con teclado, cuando se tabula, entonces cada control muestra el contorno lima.
- Dado `prefers-reduced-motion: reduce`, entonces no hay animaciones ni transiciones.

### RNF-02 Contrato de pruebas

Se conservan sin cambios:

- Landmarks y regiones: `navigation "Servidores"`, `complementary "Canales"`, `complementary "Miembros"`, `region "Conexión de voz"`, `region "Transmisiones de la sala"`, `group "Vista principal"`, `log "Mensajes"`, `list "Participantes en X"`, `list "Archivos adjuntos"`, `dialog`.
- `heading level 1` único con el nombre del servidor.
- Los nombres de botones, enlaces, labels y textos que usan las pruebas.
- Test IDs: `voice-participant`, `live-badge`, `stream-video`, `e2ee-lock`, `e2ee-status`, `decrypt-warning`, `decrypt-failed`, `plain-warning`, `not-encrypted`, `server-muted`, `server-muted-notice`, `screen-notice`, `mention-badge`, `server-mention-badge`, `unread-count`, `file-input`, `moderation-entry`, `ban-item`, `update-notice`, `ptt-indicator`, `desktop-settings`.
- Clases `.voice-status`, `.rail-user`, `.mention-me` y `[data-voice-audio]`.

Cambios permitidos en las e2e:

- Abrir el cajón de miembros mediante una ayuda `abrirMiembros(page)` en `e2e/support.ts`, usada en `chat.spec.ts` (línea 127) y `moderacion.spec.ts` (líneas 133, 163 y 171). La línea 133 (`vetar`) pulsa «Vetar a …» y no se había contado: el cajón se cierra por defecto, así que el botón no existe hasta abrirlo. No hace falta `hover()`: las acciones del cajón se ocultan solo con `opacity`, como las de las filas de canal.
- Las aserciones de posición de los tests de diseño responsive `diseño a {360,800,1280}px` de `e2e/voz.spec.ts` y `e2e/pantalla.spec.ts`. Motivo: la tarjeta de voz de RF-05 vive dentro de la barra lateral, así que ya no está «por debajo» del compositor, de la vista de transmisiones ni de la barra de canales. Las aserciones «por debajo» (`c.y + c.height <= p.y`, `v.y + v.height <= p.y`, `lateral.y + lateral.height <= p.y`) se sustituyen por estas invariantes, con los helpers locales `solapan(a, b)` (intersección de rectángulos) y `contenida(a, b)`:
  - la tarjeta está entera en pantalla y contenida en `complementary "Canales"`;
  - no se solapa con el compositor (voz), con la vista de transmisiones ni con `group "Vista principal"` (pantalla);
  - el botón «Canal de voz X», tras `scrollIntoViewIfNeeded`, tiene altura visible, está dentro de la barra lateral y la tarjeta no lo tapa.
  Se mantienen sin cambios el resto de aserciones (desbordamiento horizontal, vídeo, controles en el viewport) y las capturas. Por debajo de 40rem el CSS compacta la barra lateral (`max-height: 55vh`, y 75vh con «Dispositivos de audio» desplegado; cuerpo con altura mínima de 8rem y tarjeta limitada a 20vh, o 40vh con los dispositivos desplegados) para que la lista de canales siga siendo alcanzable.

Nota: `e2e/miembros.spec.ts:49,58` usa `region "Miembros"` y `heading "Miembros"` en la página de Ajustes (`SettingsPage.tsx:207`, `aria-labelledby="members-title"`), no en el cajón; no se ve afectada.

Contrato verificable (líneas de `web/` en el estado actual del código):

| Elemento | Dónde vive (archivo:línea) | Prueba que lo usa |
|---|---|---|
| `navigation "Servidores"` | `src/pages/AppLayout.tsx:103` | landmark del rail (sin prueba directa; contrato de accesibilidad) |
| Enlace «Inicio» (`aria-label`) | `src/pages/AppLayout.tsx:104` | sin prueba directa; contrato de accesibilidad |
| Botón «Crear servidor» | `src/pages/AppLayout.tsx:108` | `flujos.spec.ts`, `sesion.spec.ts`, `capturas.spec.ts` |
| `.rail-user` y texto oculto «Sesión de …» | `src/pages/AppLayout.tsx:109-112` | `sesion.spec.ts:8` |
| Botón «Salir» | `src/pages/AppLayout.tsx:113-122` | `sesion.spec.ts:51` |
| `server-mention-badge` | `src/pages/AppLayout.tsx:44` | `chat.spec.ts` (menciones) |
| `complementary "Canales"` | `src/pages/ServerView.tsx:191` | `canales.spec.ts:10,52`, `capturas.spec.ts:43`, `chat.spec.ts:150` |
| `h1` con el nombre del servidor | `src/pages/ServerView.tsx:193` | `canales.spec.ts:38`, `flujos.spec.ts:10,27,45`, `invitaciones.spec.ts:33`, `moderacion.spec.ts:155`, `capturas.spec.ts:41` |
| `section[aria-label="Canales de texto\|voz"]` y «Crear canal de …» | `src/pages/ServerView.tsx:201-206` | `canales.spec.ts` |
| `unread-count`, `mention-badge` | `src/pages/ServerView.tsx:56-57` | `mention-badge`: `chat.spec.ts`; `unread-count`: sin prueba directa, se conserva por contrato |
| Renombrar/Borrar canal | `src/pages/ServerView.tsx:62-63` | `canales.spec.ts` |
| «Canal de voz X» (botón de entrada) | `src/pages/ServerView.tsx:78` | `voz.spec.ts` |
| `group "Vista principal"`, «Chat», «Transmisiones (n)» | `src/pages/ServerView.tsx:242-249` | `pantalla.spec.ts` |
| `complementary "Miembros"` | `src/pages/ServerView.tsx:267` | `chat.spec.ts:127`, `moderacion.spec.ts:133,163,171` |
| Presencia `role=img` y «Expulsar a»/«Vetar a» | `src/pages/ServerView.tsx:96-101` | `moderacion.spec.ts` |
| `region "Conexión de voz"` | `src/voice/VoicePanel.tsx:46` | `voz.spec.ts`, `pantalla.spec.ts`, `e2ee.spec.ts` |
| Tarjeta de voz dentro de `complementary "Canales"` (portal al dock) | `src/voice/VoicePanel.tsx`, `src/voice/VoiceDock.tsx` | tests `diseño a …px` de `voz.spec.ts` y `pantalla.spec.ts` (invariantes de posición, ver arriba) |
| `.voice-status` (`role=status`, `data-status`) | `src/voice/VoicePanel.tsx:47` | `voz.spec.ts` |
| `e2ee-status` | `src/voice/VoicePanel.tsx:53` | `e2ee.spec.ts` |
| `decrypt-warning`, `plain-warning` | `src/voice/VoicePanel.tsx:55,63` | `e2ee.spec.ts` |
| `server-muted-notice`, `screen-notice`, `ptt-indicator` | `src/voice/VoicePanel.tsx:66,68,70` | `server-muted-notice`: `moderacion.spec.ts:74,85`; `screen-notice`: `moderacion.spec.ts`, `pantalla.spec.ts`; `ptt-indicator`: sin prueba directa, se conserva por contrato |
| `list "Participantes en X"` | `src/voice/VoiceParticipants.tsx:61` | `voz.spec.ts:20` (helper `participantes`) |
| `voice-participant` y `data-speaking` | `src/voice/VoiceParticipants.tsx:67` | `voz.spec.ts` |
| `live-badge` | `src/voice/VoiceParticipants.tsx:72` | `e2ee.spec.ts`, `moderacion.spec.ts`, `pantalla.spec.ts` |
| `decrypt-failed`, `not-encrypted` | `src/voice/VoiceParticipants.tsx:111-112` | `e2ee.spec.ts` |
| `server-muted`, `e2ee-lock` (iconos con `role=img`) | `src/voice/icons.tsx:36,49` | `server-muted`: `moderacion.spec.ts`; `e2ee-lock`: `e2ee.spec.ts`; el `img` «Silenciado» y la cuenta 0 de `img`: `voz.spec.ts:113-117,154` |
| `[data-voice-audio]` (elemento `audio`; `dataset.voiceAudio`) | `src/voice/controller.ts:520` | `voz.spec.ts:21` y `controller.test.ts`, `controller.e2ee.test.ts` |
| `region "Transmisiones de la sala"`, `stream-video` | `src/voice/StreamStage.tsx:41,47` | `pantalla.spec.ts` |
| «Nadie está compartiendo pantalla…» | `src/voice/StreamStage.tsx:64` | `pantalla.spec.ts:217` |
| `log "Mensajes"` | `src/chat/ChatChannel.tsx:238-241` | `chat.spec.ts` |
| `list "Archivos adjuntos"` | `src/chat/Composer.tsx:177` | `chat.spec.ts` |
| `file-input` | `src/chat/Composer.tsx:199` | `chat.spec.ts` |
| textarea «Mensaje en X» | `src/chat/Composer.tsx:209` | `chat.spec.ts` |
| `listbox "Miembros"` (menciones) | `src/chat/Composer.tsx:219` | `chat.spec.ts` |
| `.mention-me` | `src/chat/MessageContent.tsx:21` | `chat.spec.ts`, `content.test.tsx` |
| `dialog` | `src/components/Modal.tsx:51` | `canales.spec.ts`, `chat.spec.ts`, `e2ee.spec.ts`, `invitaciones.spec.ts`, `miembros.spec.ts`, `moderacion.spec.ts` |
| `ban-item`, `moderation-entry` | `src/pages/SettingsPage.tsx:299,344` | `moderacion.spec.ts`, `miembros.spec.ts:58` |
| `update-notice` | `src/desktop/UpdateNotice.tsx:44` | sin prueba directa; se conserva por contrato |
| `desktop-settings` | `src/desktop/DesktopSection.tsx:51` | sin prueba directa; se conserva por contrato |

### RNF-03 Restricciones

- Sin dependencias npm nuevas, sin cambios de API, CSP ni `desktop/`.
- Licencias OFL incluidas junto a las fuentes.
- `node .githooks/scan-leaks.mjs --all` limpio.
- `npm run build`, `npm run lint` y `npm test` en verde (desde `web/`).

**Criterios de aceptación**

- `git diff` de `web/package.json` y `web/package-lock.json` vacío.
- `git diff --stat` sin archivos en `api/`, `infra/` ni `desktop/`.
- Existen `OFL-BricolageGrotesque.txt` y `OFL-JetBrainsMono.txt` junto a los woff2.

### RNF-04 Responsive

- >= 60rem: rail, barra lateral, chat y cajón.
- < 60rem: el cajón se superpone al chat.
- < 40rem: columna única, como hoy.
- Ventana de Tauri: los avisos fijos (`.notice`, `update-notice`) no tapan la cabecera.

**Criterios de aceptación**

- Capturas a 1440x900 y 1024x768 (y una por debajo de 40rem) coinciden con el mockup en estructura.
- En la app de escritorio (`npm run dev` de `desktop/`) los avisos no ocultan la cabecera del canal.
