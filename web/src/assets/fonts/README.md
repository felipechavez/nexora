# Fuentes autoalojadas

Archivos woff2 servidos desde el mismo origen (la CSP de producción no cambia y no hay peticiones a terceros). Licencia SIL OFL 1.1: ver `OFL-BricolageGrotesque.txt` y `OFL-JetBrainsMono.txt`.

Se descargaron solo los archivos (sin instalar paquetes npm) de los paquetes publicados de Fontsource, a través de jsDelivr:

| Archivo | Origen |
|---|---|
| `bricolage-grotesque-{latin,latin-ext}-opsz-normal.woff2` | https://cdn.jsdelivr.net/npm/@fontsource-variable/bricolage-grotesque@5.3.1/files/ (variable, ejes `opsz` y `wght`) |
| `jetbrains-mono-{latin,latin-ext}-{400,600}-normal.woff2` | https://cdn.jsdelivr.net/npm/@fontsource/jetbrains-mono@5.3.1/files/ |
| `OFL-*.txt` | `LICENSE` de cada paquete, en las mismas versiones |

Versión de origen: `5.3.1` de ambos paquetes de Fontsource. Los rangos Unicode de los `@font-face` en `src/styles.css` son los de esos paquetes.
