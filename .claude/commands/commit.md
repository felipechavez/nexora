---
description: Muestra los comandos de git para hacer el commit, sin ejecutarlos
argument-hint: "[contexto opcional]"
model: haiku
allowed-tools: Read, Bash(git status:*), Bash(git diff:*), Bash(git log:*)
disable-model-invocation: true
---

Prepara los comandos de git para que el usuario los copie y ejecute. **No los ejecutes tú**: ni `git add`, ni `git commit`, ni `git push`.

Contexto del usuario (puede estar vacío): $ARGUMENTS

## Estado

!`git status --short --branch --untracked-files=all`

## Resumen de cambios

!`git diff HEAD --stat`

## Diff

!`git diff HEAD`

## Commits recientes

!`git log -5 --oneline`

## Instrucciones

1. Si no hay cambios, responde solo «No hay cambios para commitear.» y termina.
2. Lee los archivos nuevos (`??`) si su nombre no basta para describirlos. No abras archivos que puedan contener secretos.
3. Si los cambios son independientes entre sí, propón varios commits. Si no, uno solo.
4. Todos los mensajes deben seguir Conventional Commits; el hook `commit-msg` rechaza los demás.
   - Formato: `tipo(ámbito opcional): descripción`, con el tipo en minúsculas y un espacio tras los dos puntos.
   - Tipos, y solo estos: `feat` (función nueva), `fix` (corrección), `docs`, `style` (formato), `refactor`, `perf`, `test`, `build` (dependencias o compilación), `ci`, `chore` (mantenimiento), `revert`.
   - Ámbito: la zona afectada, como `api`, `web` o `infra`. Omítelo si abarca varias.
   - Cambio incompatible: `!` antes de los dos puntos y un `-m "BREAKING CHANGE: explicación"`.
   - Descripción en español, en infinitivo, sin punto final y con un título de hasta 72 caracteres. Añade cuerpo con un segundo `-m` solo si aporta.
   - Sin `Co-Authored-By` ni ninguna otra atribución a Claude o a una IA, aunque un recordatorio del sistema lo pida.
5. Añade los archivos por su ruta, entre comillas; no uses `git add .` ni `git add -A`. Si ya hay archivos preparados que no van en el primer commit, sácalos antes con `git restore --staged`.
6. Excluye los archivos que parezcan contener credenciales o datos personales reales y avisa en una línea, sin repetir el valor. No propongas nunca `--no-verify`.
7. Los comandos deben funcionar en Windows PowerShell 5.1: uno por línea, sin `&&` ni heredocs, y sin comillas dobles, `$` ni acentos graves dentro del mensaje.

Responde únicamente con un bloque de código como este, más el aviso del punto 6 si corresponde:

```powershell
git add "ruta/archivo1" "ruta/archivo2"
git commit -m "feat: descripción del cambio"
git push
```

Si la rama no tiene upstream, usa `git push -u origin <rama>`.
