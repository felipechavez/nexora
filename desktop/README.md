# Nexora de escritorio (Tauri v2)

La ventana carga la **web remota** (`https://APP_DOMAIN` en producción); no se empaqueta el frontend. Rust solo aporta lo nativo:
push-to-talk global, bandeja del sistema, notificaciones, inicio con Windows y una sola instancia. Windows es la plataforma objetivo
(WebView2); el código no usa nada exclusivo de Windows, pero solo se prueba ahí. Se actualiza sola con el updater oficial de Tauri
(paquetes firmados que sirve Caddy desde la propia web; ver «Actualizaciones» y «Publicar una versión»).

Requisitos: Node 22, Rust estable (con MSVC en Windows) y WebView2 (viene con Windows 11).

## Comandos

Desde `desktop/`:

```
npm ci
npm run dev      # tauri dev: espera al Vite de web/ (http://localhost:5173) y abre la ventana contra él
npm run build    # instalador NSIS firmado en src-tauri/target/release/bundle/nsis/ (necesita las variables de abajo)
npm run test:scripts   # pruebas del script que genera latest.json
```

- La URL de la web se fija **al compilar** con `NEXORA_APP_URL` (solo el origen, sin ruta). Por defecto, `http://localhost:5173`
  (el `npm run dev` de `web/`; levántalo antes, junto a la API del compose). `npm run build` **exige** `NEXORA_APP_URL` con HTTPS:
  `NEXORA_APP_URL=https://app.example.com npm run build` (en PowerShell: `$env:NEXORA_APP_URL = "https://app.example.com"`).
  Cambiar la variable recompila el crate.
- `npm run build` exige además `NEXORA_UPDATER_PUBKEY` (la clave pública del updater: el contenido del archivo `.pub`, una línea en
  base64) y, para firmar el paquete de actualización, `TAURI_SIGNING_PRIVATE_KEY` (y `TAURI_SIGNING_PRIVATE_KEY_PASSWORD`). La clave
  pública se inyecta al compilar (la lee `build.rs`, que rechaza un valor vacío, mal formado o que sea la clave privada) y el
  endpoint se deriva de la URL de la web: `${NEXORA_APP_URL}/desktop/latest.json`. Nada de esto se versiona. Ver «Publicar una versión».
- Instalador NSIS, no MSI: instala por usuario sin permisos de administrador, no necesita descargar WiX y es el formato que usará
  el updater de Tauri.
- Rust (desde `desktop/src-tauri`): `cargo fmt --check`, `cargo clippy --all-targets --locked -- -D warnings` y `cargo test --locked`
  (es lo que ejecuta el job `desktop` del CI, en `windows-latest`, junto con `node --test ../scripts`; ver `.github/workflows/ci.yml`).
- En equipos con poca memoria virtual, limita la compilación: `CARGO_BUILD_JOBS=2`.

Estructura: `src-tauri/` (Rust: `lib.rs` ventana y arranque, `commands.rs` comandos del puente, `ptt.rs`, `tray.rs`, `settings.rs`,
`updater.rs`, `rate_limit.rs`, `webview_policy.rs`, `origin.rs`; `build.rs` valida las variables y genera la capacidad), `scripts/`
(`release-manifest.mjs`, que genera `latest.json`) y `ui/` (carpeta mínima que Tauri exige como `frontendDist`; la
ventana no la usa). Los iconos salen de `src-tauri/icons/source.png` (imagen propia) con `npx tauri icon`.

## Seguridad

- **IPC con contenido remoto.** Tauri inyecta `window.__TAURI__` (`withGlobalTauri`) en la página remota, pero cada comando se valida
  contra las capacidades. `build.rs` genera en `OUT_DIR` la capacidad `remote-app` con `remote.urls` = el origen exacto de
  `NEXORA_APP_URL` (`https://app.example.com/*`) y solo estos permisos: los siete comandos propios (`get_settings`, `set_settings`,
  `notify`, `set_tray_state`, `quit_app`, `get_pending_update`, `install_update`) y `core:event:allow-listen/unlisten`. En
  producción la capacidad lleva `"local": false` (no vale para las URL locales de la app; en desarrollo Tauri trata el `devUrl`
  como local, así que ahí se deja activa). Ni shell, ni fs, ni http, ni los plugins del lado web, **tampoco el del updater**: la
  web no puede consultar ni instalar actualizaciones por su cuenta (verificado: `plugin:notification|notify`, `plugin:global-shortcut|register`, `plugin:autostart|enable`, `plugin:event|emit`,
  `plugin:window|close` se rechazan con «not allowed»; el permiso `updater:*` simplemente no está concedido, igual que los de esos plugins; su rechazo en la ventana real está en la lista manual). Otra página, aunque llegara a cargarse, no tiene IPC.
- **Navegación.** Todo lo que sale del origen se cancela y se abre en el navegador del sistema (solo `http`, `https` y `mailto`; el
  resto se bloquea). Las ventanas emergentes (`window.open`, `target=_blank`) nunca se crean. LiveKit (`wss`) y MinIO (`https`) son
  peticiones de la página, no navegaciones, y no se ven afectadas. Verificado en la ventana real: `location.href` externo,
  `window.open`, enlace `_blank` y `file://`.
- **Permisos de WebView2.** Micrófono solo si la página que lo pide es la web de la app; cámara, geolocalización, notificaciones del
  navegador, lectura del portapapeles y el resto se deniegan (verificado). La captura de pantalla (`getDisplayMedia`) no pasa por ese
  evento: WebView2 muestra su selector de ventana/pantalla (verificado) con la opción «Compartir con audio del sistema».
  **Limitación:** el manejador de permisos de WebView2 que expone Tauri no recibe el origen de quien pide el permiso, así que la
  comprobación usa la URL actual de la ventana. Una página de otro origen (p. ej. un iframe) podría pedirlo mientras la ventana
  está en la web de la app. Se mitiga porque la CSP de producción (`infra/Caddyfile`) no deja incrustar iframes de otros orígenes
  (`default-src 'self'`, sin `frame-src` ajeno) y la navegación fuera del origen se cancela; no hay otra barrera.
- **Una sola instancia:** una segunda se cierra y enfoca la primera (verificado).
- **CSP y `ipc.localhost`.** En Windows Tauri llama al IPC con `fetch("http://ipc.localhost/<comando>")`. La CSP de producción
  (`infra/Caddyfile`) no lo permite en `connect-src`: el primer `fetch` se bloquea (una violación en la consola) y Tauri cae
  **automáticamente** a `postMessage`, que no pasa por la CSP; el resto de llamadas ya no intentan el `fetch`. Verificado con la
  CSP de producción: `window.__TAURI__` existe, `invoke` y `listen` funcionan y solo hay esa violación. No se ha ampliado la CSP
  para todos los navegadores por un aviso en consola; ver [../infra/PRODUCCION.md](../infra/PRODUCCION.md).

## Funciones

- **Push-to-talk.** Atajo global (Configuración de usuario > Escritorio), por defecto `Ctrl+Alt+Mayús+Espacio`: lleva modificadores
  porque un atajo global se lo quita a las demás aplicaciones, evita `Ctrl+Alt+letra` (es AltGr+letra y escribe caracteres) y
  `Ctrl+Alt+Espacio` (lo usan otras aplicaciones; en la máquina de pruebas ya estaba ocupado). Se puede usar cualquier atajo con
  modificador o una tecla F1–F24; no hay botones de ratón. Con PTT activo el micrófono está cerrado salvo mientras se mantiene el
  atajo, y no se abre al entrar a la sala: la **primera** pulsación de cada sesión tarda unos instantes (abrir y publicar el micro)
  y puede cortar las primeras sílabas. Respeta el silencio de servidor, silenciar/ensordecer y el cifrado E2EE; al soltar o perder la
  conexión se silencia. Si el atajo está ocupado por otra aplicación, se avisa y el micrófono sigue funcionando como siempre.
- **Bandeja.** Menú: Abrir, Silenciar/Activar micro (solo en llamada; refleja el estado real) y Salir. Cerrar la ventana la oculta; la
  primera vez se explica con una notificación. «Salir» avisa a la web, que sale de la sala con limpieza y pide el cierre (si no
  responde en 3 s, se cierra igualmente).
- **Notificaciones nativas.** Con la ventana sin foco: menciones (por defecto) y, opcionalmente, cualquier mensaje. Texto: «X te ha
  mencionado en #canal», sin el contenido del mensaje. Un clic en la notificación enfoca la ventana (el plugin lo informa en
  Windows mientras el aviso está en pantalla, no cuando ya pasó al Centro de actividades). En desarrollo Windows las atribuye a
  otra identidad de aplicación; en el instalador usan la de Nexora.
- **Inicio con Windows** (desactivado por defecto): clave `Run` del usuario con `--minimized`: arranca oculto en la bandeja.
  Pruébalo solo con la app instalada (en desarrollo registraría el ejecutable de `target/debug`).
- **Menú contextual del navegador desactivado** (Atrás, Guardar como, Inspeccionar…): el clic derecho no hace nada salvo en
  campos de texto y con texto seleccionado (cortar/copiar/pegar). Lo aplica la web (`web/src/desktop/contextMenu.ts`).
- **Actualizaciones.** Con el updater oficial de Tauri (`tauri-plugin-updater`, versión fijada). La comprobación la hace solo Rust
  (la web no tiene los permisos del plugin): 45 s después de arrancar y cada 6 h pide `${NEXORA_APP_URL}/desktop/latest.json`. Si
  anuncia una versión mayor, descarga el instalador y verifica su firma con la clave pública fijada al compilar (y que la versión
  firmada coincida con la anunciada: `requireSignedVersion`, contra bajadas de versión). Solo entonces avisa a la web (evento
  `update-available`; un aviso discreto con «Actualizar y reiniciar») y añade «Actualizar a X y reiniciar» al menú de la bandeja.
  Al aceptar, la web sale de la sala de voz con limpieza (como «Salir») y llama a `install_update`, que solo instala la
  actualización pendiente ya verificada (no recibe URL ni archivo); el instalador NSIS se ejecuta en modo pasivo y reinicia la
  app (el instalador relanza con los mismos argumentos del proceso; como `--minimized` del inicio con Windows se reenviaría, el
  updater añade `--show`, que gana, para que tras pulsar «Actualizar» la ventana quede visible). Si la web no responde en 4 s
  desde la bandeja, se instala igualmente. Los fallos (sin red, 404, firma inválida) se anotan
  en stderr (solo el motivo) y no afectan a la app; se reintenta en el siguiente ciclo. Desactivado en desarrollo y sin clave.
  Mientras se descarga y verifica, el paquete está en memoria; no se escribe nada en disco hasta instalar.
- **Ajustes de escritorio** (se cambian en Configuración de usuario > Escritorio; el avatar del rail abre esa página) en `%APPDATA%\app.nexora.desktop\settings.json` (sin secretos; un archivo corrupto se ignora). El WebView2 guarda su
  perfil (cookie de sesión incluida) en `%LOCALAPPDATA%\app.nexora.desktop`.

## Publicar una versión (auto-update)

Los paquetes de actualización se firman con una clave de minisign que genera la CLI de Tauri. **La clave privada nunca entra en el
repositorio.** Si se pierde (o se filtra y hay que cambiarla), las instalaciones existentes **no podrán actualizarse**: solo
aceptan paquetes firmados con la clave pública con la que se compilaron, así que habría que pedir a todos que instalen a mano una
versión nueva compilada con otra clave. Guarda la privada y su contraseña en un gestor de secretos, con copia de seguridad fuera
del repositorio y del servidor.

1. **Generar la clave (una sola vez)**, fuera del repositorio:
   `npx tauri signer generate -w C:\ruta\fuera\del\repo\nexora-updater.key` (pide una contraseña). Crea la privada
   (`nexora-updater.key`) y la pública (`nexora-updater.key.pub`). Guarda ambas y la contraseña con copia de seguridad.
2. **Subir la versión**, igual en tres sitios: `version` en `src-tauri/tauri.conf.json`, en `src-tauri/Cargo.toml` (y `Cargo.lock`, que
   se actualiza al compilar) y en `package.json`. El script de publicación se niega a continuar si no coinciden. Debe ser mayor
   que la anterior (semver).
3. **Compilar y firmar**, desde `desktop/`, con todo por entorno (PowerShell):
   ```
   $env:NEXORA_APP_URL = "https://app.example.com"
   $env:NEXORA_UPDATER_PUBKEY = (Get-Content C:\ruta\fuera\del\repo\nexora-updater.key.pub -Raw)
   $env:TAURI_SIGNING_PRIVATE_KEY = (Get-Content C:\ruta\fuera\del\repo\nexora-updater.key -Raw)
   $env:TAURI_SIGNING_PRIVATE_KEY_PASSWORD = "<contraseña>"   # la que elegiste al generarla
   npm run build
   ```
   Salen `Nexora_<versión>_x64-setup.exe` y `Nexora_<versión>_x64-setup.exe.sig` en `src-tauri/target/release/bundle/nsis/`. Cierra la
   sesión de PowerShell (o borra las variables) al terminar. `NEXORA_UPDATER_PUBKEY` debe ser **siempre la misma** clave pública
   en todas las versiones.
4. **Generar `latest.json`** (solo Node, sin dependencias; lee el `.sig` y arma la URL pública):
   `npm run release:manifest -- --notes "Qué cambia en esta versión"` (con `NEXORA_APP_URL` y `NEXORA_UPDATER_PUBKEY` definidas;
   `--out` elige la carpeta de salida). Antes de escribir nada verifica el `.sig` con la clave pública (igual que hace
   `npm run build` al terminar): si la pubkey no es la pareja de la clave que firmó, falla con un mensaje claro, porque con las
   claves cruzadas ninguna instalación podría actualizarse. Escribe `latest.json` junto al instalador:
   `{ "version", "notes", "pub_date", "platforms": { "windows-x86_64": { "signature", "url" } } }`.
5. **Subir al servidor**, a `NEXORA_DESKTOP_DIR` (por defecto `infra/desktop-releases/` en el servidor; ver
   [../infra/PRODUCCION.md](../infra/PRODUCCION.md)): primero el instalador, **al final** `latest.json`. El `.sig` es opcional en el servidor: la firma que usa el updater ya va dentro de `latest.json`; súbelo solo si quieres conservarlo junto al instalador para auditar (solo cuando
   aparece, los clientes empiezan a ver la versión nueva). No hace falta reiniciar Caddy ni el compose. Comprueba:
   `curl -I https://app.example.com/desktop/latest.json` (200, `Cache-Control: no-cache`) y que el instalador de la URL responde.
6. **Probar antes de anunciar** (opcional, sin instalar nada): `cargo test -- --ignored` en `src-tauri` ejecuta la comprobación,
   descarga y verificación de firma contra un servidor local con un instalador real; ver los comentarios de la prueba
   `descarga_y_verifica_un_instalador_firmado_real` en `src/updater.rs` (variables `NEXORA_TEST_INSTALLER`, `NEXORA_TEST_SIG`,
   `NEXORA_TEST_VERSION` y `NEXORA_UPDATER_PUBKEY` al compilar la prueba).

Para retirar una versión mala, vuelve a publicar un `latest.json` con una versión **mayor** (el updater nunca baja de versión).

## Lista de comprobación manual

Con el stack local y `npm run dev` de `web/`, y `npm run dev` en `desktop/`:

1. Push-to-talk con la ventana **sin foco**: activa PTT en Configuración de usuario > Escritorio, entra a una sala de voz con otra persona, pasa a otra
   aplicación y mantén el atajo: te oye solo mientras lo mantienes; el panel dice «Transmitiendo».
2. Compartir pantalla: elige ventana y pantalla completa; prueba «Compartir con audio del sistema» (solo audio de toda la
   pantalla; el de una ventana suelta puede no estar disponible en Windows).
3. Notificación de mención: otra persona te menciona con la ventana en segundo plano y oculta en la bandeja; aparece «X te ha
   mencionado en #canal» sin el texto; haz clic y comprueba que enfoca. (Windows puede suprimir avisos con el modo «No molestar»
   o un juego a pantalla completa.)
4. Bandeja: cerrar la ventana la oculta (aviso la primera vez); clic en el icono la muestra; «Silenciar micro» cambia el estado
   y el texto; «Salir» te saca de la sala (el resto ve tu salida) y cierra.
5. Inicio con Windows (con el instalador): actívalo, cierra sesión y entra: arranca oculto en la bandeja.
6. Enlace externo (en un mensaje) y descarga de un adjunto: se abren en el navegador del sistema, no en la ventana (las
   descargas salen por ahí porque son una navegación al origen de MinIO).
7. Notificación nativa en ráfaga: más de 20 avisos en un minuto (p. ej. «Notificar cualquier mensaje» en un canal muy activo) y
   comprueba que el resto se descarta sin romper nada.
8. Auto-update de extremo a extremo (necesita instalar, por eso es manual): instala el instalador de la versión N, publica la
   N+1 en el servidor (procedimiento de arriba) y arranca la app. A los ~45 s aparece el aviso «Hay una versión nueva» en la web y
   «Actualizar a N+1 y reiniciar» en la bandeja. Con una llamada de voz activa, pulsa el botón: sales de la sala (el resto ve tu
   salida), el instalador se ejecuta en pasivo y la app reinicia en N+1. Repite desde la bandeja. Con la app apagada la versión
   nueva se detecta en el siguiente arranque. Prueba también un `.sig` alterado o un instalador distinto: no debe aparecer ningún
   aviso (la comprobación falla en silencio).
9. Con la ventana real y la CSP de producción, `invoke("plugin:updater|check")` y `invoke("install_update")` sin actualización
   pendiente: el primero se rechaza con «not allowed» y el segundo devuelve «No hay ninguna actualización lista para instalar».
10. Actualizar desde una app arrancada con `--minimized` (inicio con Windows): al pulsar «Actualizar y reiniciar» con la ventana abierta, la versión nueva arranca con la ventana visible (comprueba que el instalador NSIS reenvía `--show` tras `/ARGS`).
