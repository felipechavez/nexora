# Rediseño visual de `web/`: tareas

Documentos relacionados: [intent.md](intent.md) · [specs.md](specs.md) · [plan.md](plan.md)

Rutas relativas a `web/` salvo que se indique otra cosa. Verificación común de cada incremento: `npm run build`, `npm run lint`, `npm test` y la e2e relacionada en verde. Los mensajes de commit siguen Conventional Commits y no llevan atribución a IA; los ejecuta el usuario.

## A. Base

- [x] **T-01** Descargar las fuentes y licencias.
  - Requisitos: RF-01, RNF-03.
  - Archivos: `src/assets/fonts/*.woff2`, `OFL-BricolageGrotesque.txt`, `OFL-JetBrainsMono.txt`, `README.md` (URL y versión de origen).
  - Dependencias: ninguna.
  - Verificación: licencia OFL presente, tamaño total razonable (~200 KB), `package.json` sin cambios.
- [x] **T-02** `@font-face`, nuevos tokens, variables de radio y migración de colores sueltos.
  - Requisitos: RF-01.
  - Archivos: `src/styles.css`.
  - Dependencias: T-01.
  - Verificación: `npm run build`; `grep` de `#[0-9a-f]{3,6}` fuera de `:root` sin resultados; Red sin dominios externos.
- [x] **T-03** `:focus-visible` global y `prefers-reduced-motion`.
  - Requisitos: RNF-01.
  - Archivos: `src/styles.css`.
  - Dependencias: T-02.
  - Verificación: tabulación con contorno lima de 2 px; sin animaciones con la preferencia activa.
- [x] **T-04** Iconos decorativos.
  - Requisitos: RF-02, RF-05, RF-09 (base para ellos).
  - Archivos: `src/components/icons.tsx` (nuevo).
  - Dependencias: ninguna.
  - Verificación: `npm run build` y `npm run lint`; todos con `aria-hidden="true"` y `focusable="false"`.
- [x] **T-05** Rail: logo como enlace «Inicio», «Salir» de icono y CSS, con el rail a 76 px (`.app` de `styles.css:83`, hoy `4.5rem 1fr`).
  - Requisitos: RF-02.
  - Archivos: `src/pages/AppLayout.tsx`, `src/styles.css`.
  - Dependencias: T-02, T-04.
  - Verificación: `e2e/sesion.spec.ts` y `src/auth/AuthContext.test.tsx`.
- [x] **T-06** Revisión del supervisor del incremento A.
  - Requisitos: RF-01, RF-02, RNF-01, RNF-03.
  - Archivos: ninguno (revisión).
  - Dependencias: T-01 a T-05.
  - Verificación: informe `APROBADO` o `CAMBIOS REQUERIDOS`.

## B. Barra lateral y voz

- [x] **T-07** Cabecera con métricas, engranaje «Ajustes», grupos y filas de canal.
  - Requisitos: RF-03.
  - Archivos: `src/pages/ServerView.tsx`, `src/styles.css`.
  - Dependencias: T-05.
  - Verificación: `e2e/canales.spec.ts` y `e2e/flujos.spec.ts`.
- [x] **T-08** Tarjeta de sala, estado del participante, `SpeakingBars` y «Sala vacía».
  - Requisitos: RF-04.
  - Archivos: `src/pages/ServerView.tsx`, `src/voice/VoiceParticipants.tsx`, `src/styles.css`.
  - Dependencias: T-07.
  - Verificación: `e2e/voz.spec.ts` (incluida la cuenta 0 de `img`, líneas 117 y 154).
- [x] **T-09** `VoiceDockContext`, ranura en la barra lateral y portal en `VoicePanel` con alternativa.
  - Requisitos: RF-05.
  - Archivos: `src/voice/VoiceDock.tsx` (nuevo), `src/pages/AppLayout.tsx`, `src/pages/ServerView.tsx`, `src/voice/VoicePanel.tsx`, prueba de Vitest del portal.
  - Dependencias: T-07.
  - Verificación: Vitest del portal (con y sin destino); `region "Conexión de voz"` una sola vez.
- [x] **T-10** Restyle de la tarjeta lima, botones de icono y avisos sobre lima.
  - Requisitos: RF-05.
  - Archivos: `src/voice/VoicePanel.tsx`, `src/styles.css`.
  - Dependencias: T-04, T-09.
  - Verificación: e2e `voz`, `pantalla`, `e2ee` y `moderacion`.
- [x] **T-11** Perfil al pie de la barra lateral.
  - Requisitos: RF-06.
  - Archivos: `src/pages/ServerView.tsx` (o `src/components/`), `src/styles.css`.
  - Dependencias: T-09.
  - Verificación: nombre y rol visibles; `--owner` solo para Propietario.
- [x] **T-12** Revisión del supervisor del incremento B.
  - Requisitos: RF-03, RF-04, RF-05, RF-06.
  - Archivos: ninguno (revisión).
  - Dependencias: T-07 a T-11.
  - Verificación: informe del supervisor.

## C. Área principal

- [x] **T-13** Cabecera del canal, control segmentado y botón de miembros.
  - Requisitos: RF-07.
  - Archivos: `src/pages/ServerView.tsx`, `src/styles.css`.
  - Dependencias: T-07.
  - Verificación: `e2e/pantalla.spec.ts` (`group "Vista principal"`); `aria-expanded` y `aria-controls`.
- [x] **T-14** `normalize` y `groupMembers` con pruebas.
  - Requisitos: RF-10.
  - Archivos: `src/chat/members.ts`, `src/chat/members.test.ts` (nuevo).
  - Dependencias: ninguna.
  - Verificación: `npm test` (filtro sin mayúsculas ni acentos, grupos vacíos, orden).
- [x] **T-15** `MembersDrawer`, persistencia, Escape, buscador, rejilla y superposición bajo 60rem.
  - Requisitos: RF-10, RNF-04.
  - Archivos: `src/pages/MembersDrawer.tsx` (nuevo), `src/pages/ServerView.tsx`, `src/styles.css`, `src/pages/MembersDrawer.test.tsx` (nuevo).
  - Dependencias: T-13, T-14.
  - Verificación: Vitest de persistencia, Escape y búsqueda.
- [x] **T-16** Ayuda `abrirMiembros` y su uso.
  - Requisitos: RNF-02, RF-10.
  - Archivos: `e2e/support.ts`, `e2e/chat.spec.ts` (línea 127), `e2e/moderacion.spec.ts` (líneas 133, 163 y 171; la 133, «vetar», pulsa «Vetar a …» y no se había contado: el cajón se cierra por defecto).
  - Dependencias: T-15.
  - Verificación: `e2e/chat.spec.ts` y `e2e/moderacion.spec.ts` en verde; sin otros cambios en las e2e.
- [x] **T-17** Restyle de mensajes y avatar en `MessageItem`.
  - Requisitos: RF-08.
  - Archivos: `src/chat/MessageItem.tsx`, `src/styles.css`.
  - Dependencias: T-02.
  - Verificación: `e2e/chat.spec.ts`; mensajes agrupados, pendientes y `.mention-me` intactos.
- [x] **T-18** `fill()` en `Composer`, estado vacío con sugerencias en `ChatChannel` y prueba de que no se envía.
  - Requisitos: RF-08, RF-09.
  - Archivos: `src/chat/Composer.tsx`, `src/chat/ChatChannel.tsx`, pruebas Vitest nuevas.
  - Dependencias: T-17.
  - Verificación: Vitest (texto en el textarea, foco, sin envío); un único `h1` en la página.
- [x] **T-19** Restyle del compositor y botón Enviar de icono.
  - Requisitos: RF-09.
  - Archivos: `src/chat/Composer.tsx`, `src/styles.css`.
  - Dependencias: T-04, T-18.
  - Verificación: `e2e/chat.spec.ts` (envío, adjuntos, menciones).
- [x] **T-20** Revisión del supervisor del incremento C.
  - Requisitos: RF-07, RF-08, RF-09, RF-10, RNF-02.
  - Archivos: ninguno (revisión).
  - Dependencias: T-13 a T-19.
  - Verificación: informe del supervisor.

## D. Cierre

- [x] **T-21** `StreamStage` y su estado vacío (conservando «Nadie está compartiendo pantalla»).
  - Requisitos: RF-11.
  - Archivos: `src/voice/StreamStage.tsx`, `src/styles.css`.
  - Dependencias: T-10, T-18.
  - Verificación: `e2e/pantalla.spec.ts` (incluida la línea 217).
- [x] **T-22** Ajustes, Auth, Inicio, diálogos y avisos con tokens.
  - Requisitos: RF-12.
  - Archivos: `src/styles.css`, mínimos en `src/pages/SettingsPage.tsx`, `src/pages/AuthPages.tsx`, `src/pages/HomePage.tsx`, `src/components/Modal.tsx`.
  - Dependencias: T-02.
  - Verificación: `e2e/miembros.spec.ts`, `e2e/invitaciones.spec.ts`, `e2e/sesion.spec.ts`.
- [x] **T-23** Responsive y prueba en la app Tauri. Nota: la prueba en Tauri/WebView2 queda como paso manual del usuario (no se ejecutó `desktop/`).
  - Requisitos: RNF-04.
  - Archivos: `src/styles.css`.
  - Dependencias: T-15, T-22.
  - Verificación: `npm run dev` de `desktop/` sin inyectar teclas ni abrir el navegador del usuario; capturas a 1440x900, 1024x768 y por debajo de 40rem; avisos fijos sin tapar la cabecera.
- [x] **T-24** Contraste AA y navegación con teclado.
  - Requisitos: RNF-01.
  - Archivos: `src/styles.css`.
  - Dependencias: T-22.
  - Verificación: contrastes medidos y anotados (`--dim` sobre `--bg-sidebar`, texto oscuro sobre lima); recorrido completo con teclado.
- [x] **T-25** Verificación global.
  - Requisitos: RNF-03, RNF-02.
  - Archivos: ninguno.
  - Dependencias: T-21 a T-24.
  - Verificación: `npm run build`, `npm run lint`, `npm test`, `npm run test:e2e`, `node .githooks/scan-leaks.mjs --all` y comparación de capturas con el mockup.
- [x] **T-26** Revisión final del supervisor con la lista de RNF-02.
  - Requisitos: todos.
  - Archivos: ninguno (revisión). Propuesta de mensaje de commit en Conventional Commits, sin atribución a IA. Decidir con el usuario si `design/` se versiona.
  - Dependencias: T-25.
  - Verificación: informe del supervisor; dos rechazos seguidos implican consultar al usuario.

## Trazabilidad requisito a tareas

| Requisito | Tareas |
|---|---|
| RF-01 Tokens y tipografía | T-01, T-02 |
| RF-02 Rail | T-04, T-05 |
| RF-03 Barra lateral | T-07 |
| RF-04 Sala de voz como tarjeta | T-08 |
| RF-05 Tarjeta de voz (dock) | T-04, T-09, T-10 |
| RF-06 Perfil | T-11 |
| RF-07 Cabecera del canal | T-13 |
| RF-08 Mensajes y estado vacío | T-17, T-18 |
| RF-09 Compositor | T-04, T-18, T-19 |
| RF-10 Cajón de miembros | T-14, T-15, T-16 |
| RF-11 Transmisiones | T-21 |
| RF-12 Resto de pantallas | T-22 |
| RNF-01 Accesibilidad | T-03, T-24 |
| RNF-02 Contrato de pruebas | T-16, T-20, T-25, T-26 |
| RNF-03 Restricciones | T-01, T-25 |
| RNF-04 Responsive | T-15, T-23 |
