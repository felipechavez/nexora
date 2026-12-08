#!/usr/bin/env bash
# Funciones comunes de backup.sh y restore.sh (se cargan con "source"; no se ejecuta directamente).
# Guía: infra/PRODUCCION.md (sección "Copias de seguridad").
#
# Variables de entorno opcionales (sin ellas, el comportamiento es el del VPS de producción):
#   NEXORA_COMPOSE_FILES  archivos compose separados por ":" (por defecto infra/docker-compose.prod.yml)
#   NEXORA_ENV_FILE       archivo de variables (por defecto infra/.env)
#   NEXORA_PROJECT        nombre del proyecto de compose (por defecto el del propio compose: nexora-prod)
#   BACKUP_DIR            destino de las copias (por defecto /var/backups/nexora)
#   BACKUP_RETENTION_DAYS días que se conservan las copias (por defecto 14)
#   BACKUP_BUCKETS        buckets de MinIO a copiar, separados por espacios (por defecto nexora-attachments)
# BACKUP_DIR y BACKUP_RETENTION_DAYS también pueden ir en infra/.env; la variable de entorno tiene prioridad.

# Imagen del cliente de MinIO, fijada por versión y digest del índice multiarquitectura. Misma versión que el servidor
# (MinIO ya no publica imágenes oficiales: se usa el fork pgsty, como en el compose).
MC_IMAGE="pgsty/mc:RELEASE.2026-08-04T00-00-00Z@sha256:b57234d21057175b6c3358509733128e35da330094aaacf37bf33348b11d1f92"

# Los archivos creados solo los lee su propietario (archivos 600, directorios 700).
umask 077

INFRA_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ENV_FILE="${NEXORA_ENV_FILE:-$INFRA_DIR/.env}"
COMPOSE_FILES="${NEXORA_COMPOSE_FILES:-$INFRA_DIR/docker-compose.prod.yml}"

log() { printf '%s %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"; }
die() { log "ERROR: $*" >&2; exit 1; }

# Valor de una variable de ENV_FILE (última asignación), interpretado como docker compose: se recortan espacios;
# con comillas dobles o simples, el valor es lo que hay hasta la comilla de cierre (lo que siga se ignora); sin
# comillas, se ignora un comentario " # ..." y los espacios finales. No se hace "source" del archivo.
env_file_get() {
  [[ -f "$ENV_FILE" ]] || return 0
  local line
  line="$(grep -E "^[[:space:]]*(export[[:space:]]+)?$1=" "$ENV_FILE" | tail -n 1 || true)"
  line="${line#*=}"
  line="${line%$'\r'}"
  line="${line#"${line%%[![:space:]]*}"}"
  local sq="'"
  case "$line" in
    \"*) line="${line:1}"; [[ "$line" == *\"* ]] || die "$1 en $ENV_FILE: comilla doble sin cerrar."; line="${line%%\"*}" ;;
    "$sq"*) line="${line:1}"; [[ "$line" == *"$sq"* ]] || die "$1 en $ENV_FILE: comilla simple sin cerrar."; line="${line%%"$sq"*}" ;;
    *) line="${line%%[[:space:]]#*}"; line="${line%"${line##*[![:space:]]}"}" ;;
  esac
  printf '%s' "$line"
}

# Una sola operación (copia o restauración) a la vez, con el mismo bloqueo. Requiere BACKUP_DIR creado.
acquire_lock() {
  if command -v flock >/dev/null 2>&1; then
    exec 9>"$BACKUP_DIR/.backup.lock"
    flock -n 9 || die "ya hay otra copia o restauración en curso."
  fi
}

load_config() {
  [[ -f "$ENV_FILE" ]] || die "no existe $ENV_FILE (copia infra/env.prod.example a infra/.env)."
  BACKUP_DIR="${BACKUP_DIR:-$(env_file_get BACKUP_DIR)}"
  BACKUP_DIR="${BACKUP_DIR:-/var/backups/nexora}"
  BACKUP_RETENTION_DAYS="${BACKUP_RETENTION_DAYS:-$(env_file_get BACKUP_RETENTION_DAYS)}"
  BACKUP_RETENTION_DAYS="${BACKUP_RETENTION_DAYS:-14}"
  BACKUP_BUCKETS="${BACKUP_BUCKETS:-nexora-attachments}"

  [[ "$BACKUP_DIR" == /* ]] || die "BACKUP_DIR debe ser una ruta absoluta (es '$BACKUP_DIR')."
  BACKUP_DIR="${BACKUP_DIR%/}"
  case "$BACKUP_DIR" in
    ''|/|/bin|/boot|/dev|/etc|/home|/lib|/lib64|/opt|/proc|/root|/run|/sbin|/srv|/sys|/usr|/var|/tmp)
      die "BACKUP_DIR '$BACKUP_DIR' no es un directorio dedicado a las copias." ;;
  esac
  [[ "$BACKUP_RETENTION_DAYS" =~ ^[0-9]+$ && "$BACKUP_RETENTION_DAYS" -ge 1 ]] \
    || die "BACKUP_RETENTION_DAYS debe ser un entero >= 1."
  [[ "$BACKUP_BUCKETS" =~ ^[a-z0-9][a-z0-9.\ -]*$ ]] || die "BACKUP_BUCKETS contiene caracteres no válidos."

  COMPOSE=(docker compose --env-file "$ENV_FILE")
  local f
  IFS=: read -r -a _files <<< "$COMPOSE_FILES"
  for f in "${_files[@]}"; do COMPOSE+=(-f "$f"); done
  if [[ -n "${NEXORA_PROJECT:-}" ]]; then COMPOSE+=(-p "$NEXORA_PROJECT"); fi
}

# Prepara el cliente de MinIO: red del contenedor de MinIO y credenciales. Las credenciales se leen del propio
# contenedor (las que resolvió compose desde infra/.env) y viajan al contenedor de mc por variable de entorno
# (MC_HOST_src), nunca en la línea de comandos, que se vería en "ps".
mc_setup() {
  local cid user pass
  cid="$("${COMPOSE[@]}" ps -q minio)"
  [[ -n "$cid" ]] || die "el servicio minio no está en marcha."
  MC_NETWORK="$(docker inspect --format '{{range $name, $_ := .NetworkSettings.Networks}}{{$name}}{{"\n"}}{{end}}' "$cid" | head -n 1)"
  [[ -n "$MC_NETWORK" ]] || die "no se pudo determinar la red de minio."
  user="$("${COMPOSE[@]}" exec -T minio sh -c 'printf %s "$MINIO_ROOT_USER"')"
  pass="$("${COMPOSE[@]}" exec -T minio sh -c 'printf %s "$MINIO_ROOT_PASSWORD"')"
  # Van dentro de una URL: solo se admiten caracteres que no necesitan codificarse (openssl rand -hex los cumple).
  [[ "$user" =~ ^[A-Za-z0-9._~-]+$ && "$pass" =~ ^[A-Za-z0-9._~-]+$ ]] \
    || die "MINIO_ROOT_USER y MINIO_ROOT_PASSWORD solo pueden contener letras, números y . _ ~ - para las copias."
  export MC_HOST_src="http://${user}:${pass}@minio:9000"
}

# mc_run <modo-del-volumen: ro|rw> <directorio-del-host> <argumentos de mc...>
# El directorio del host se monta en /data. MSYS_NO_PATHCONV evita que Git Bash reescriba rutas (solo afecta a pruebas en Windows).
mc_run() {
  local mode="$1" dir="$2"
  shift 2
  MSYS_NO_PATHCONV=1 docker run --rm --network "$MC_NETWORK" --user "$(id -u):$(id -g)" \
    -e MC_HOST_src -e MC_CONFIG_DIR=/tmp/.mc -v "$dir:/data:$mode" "$MC_IMAGE" "$@"
}
