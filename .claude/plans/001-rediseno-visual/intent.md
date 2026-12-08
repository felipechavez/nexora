# Rediseño visual de `web/`: intención

Documentos relacionados: [specs.md](specs.md) · [plan.md](plan.md) · [tasks.md](tasks.md)

## Contexto

La carpeta `design/rediseño/` (aún sin versionar en git) contiene un mockup. `Chat Simplificado.dc.html` es el objetivo visual y `uploads/pasted-1796621097115-0.png` es una captura de la interfaz actual. El usuario quiere llevar esas mejoras visuales al cliente `web/`.

Esta documentación (intención, requisitos, diseño técnico y tareas) guía una implementación posterior. Escribir estos cuatro documentos no implementa el rediseño. La carpeta se llama `001-rediseno-visual` (numerada porque habrá más planes) y va en ASCII para evitar problemas de rutas con `ñ` en Windows y en CI.

## Problema

La interfaz actual (captura en `design/rediseño/uploads/`) es funcional pero plana:

- Los botones son de texto genérico.
- La jerarquía tipográfica es débil.
- El panel de miembros está siempre abierto y roba ancho al chat.
- La barra de voz es una franja de botones al pie.
- Un canal vacío no tiene ninguna presencia visual ni invita a escribir.

## Objetivo

Adoptar el lenguaje visual de `design/rediseño/Chat Simplificado.dc.html`:

- Tema oscuro cálido con fondos `#111114`, `#18181c` y `#1d1d22`.
- Acento lima `#c6f36b`.
- Tipografía Bricolage Grotesque y JetBrains Mono para metadatos.
- Superficies redondeadas y controles de icono.
- Tarjeta de voz lima al pie de la barra lateral.
- Sala de voz como tarjeta que muestra quién habla.
- Cajón de miembros con buscador.
- Estado vacío del canal con sugerencias.

## Resultado esperado

Misma funcionalidad y misma accesibilidad, sin cambios en la API, y las suites de Vitest y Playwright en verde. Las e2e solo admiten los ajustes mínimos que exige el cajón de miembros (ver RNF-02 en [specs.md](specs.md)).

## Decisiones del usuario

1. **Barra de voz: variante tarjeta.** Es un bloque lima al pie de la barra lateral. Encaja con el mockup y deja libre el pie del área de chat.
2. **Fuentes autoalojadas.** Archivos woff2 con licencia OFL dentro de `web/`. Así la CSP de producción (`default-src 'self'; style-src 'self'`, en `infra/Caddyfile:75`) no cambia, no hay peticiones a terceros y la app de escritorio funciona sin red externa.
3. **Miembros como cajón.** Está cerrado por defecto, recuerda si lo abres, tiene buscador y agrupa en EN LÍNEA y DESCONECTADOS. Devuelve ancho al chat.
4. **Estado vacío con sugerencias que rellenan el compositor.** Los botones de sugerencia ponen su texto en el compositor sin enviarlo, para que el usuario lo edite antes de enviar.

## Principios

- Conservar los nombres accesibles, los landmarks y los test IDs (contrato de pruebas, RNF-02).
- Los iconos nuevos son decorativos (`aria-hidden`) dentro de botones con `aria-label`.
- Respetar `prefers-reduced-motion`.
- Sin dependencias npm nuevas.
- Cambios solo en `web/`, más estos documentos.

## Fuera de alcance

- Backend, `infra/` (la CSP no cambia) y `desktop/`.
- Funciones nuevas que el mockup sugiere pero que no existen: cámara, crear servidor desde otro sitio, perfil editable.
- La variante «flotante» de la barra de voz.
- Pestañas siempre visibles: siguen apareciendo solo con llamada activa en el servidor.
- Tema claro.
- Rediseño de la maquetación de Ajustes, Auth e Inicio: solo heredan tokens y fuentes.
- Datos de demostración del mockup («Base E2E», «PRueba», 88 miembros): no se copian.

## Referencias

- Mockup objetivo: `design/rediseño/Chat Simplificado.dc.html`.
- Captura de la interfaz actual: `design/rediseño/uploads/pasted-1796621097115-0.png`.
- Arquitectura y fases: `plan-arquitectura-y-fases.md` (raíz del repositorio).
- Convenciones y comandos: `AGENTS.md`.
