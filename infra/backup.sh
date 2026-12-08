#!/usr/bin/env bash
# Copia de seguridad de producción: PostgreSQL (pg_dump, formato custom) y los buckets de MinIO (mc mirror).
# Redis y LiveKit no se respaldan: su estado es efímero (presencia, conexiones, salas activas).
# Uso: infra/backup.sh   (ver variables en infra/backup-common.sh y la guía en infra/PRODUCCION.md)
# Sale con código distinto de 0 si algo falla, para que cron lo detecte.
set -euo pipefail

# shellcheck source=backup-common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/backup-common.sh"
load_config

mkdir -p "$BACKUP_DIR"
chmod 700 "$BACKUP_DIR"

acquire_lock

# Restos de copias interrumpidas sin trap (SIGKILL, corte de luz): directorios reales .tmp-* con más de un día.
# Con el bloqueo tomado no hay otra copia en curso. find sin -L no sigue enlaces simbólicos.
find "$BACKUP_DIR" -mindepth 1 -maxdepth 1 -type d -name '.tmp-*' -mmin +1440 -print -exec rm -rf -- {} +   | while read -r old; do log "Limpieza: borrado el resto de copia interrumpida $old"; done

STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
FINAL="$BACKUP_DIR/$STAMP"
TMP="$BACKUP_DIR/.tmp-$STAMP"
[[ ! -e "$FINAL" ]] || die "ya existe $FINAL."

# La copia se construye en un directorio temporal y se renombra al terminar: nunca queda una copia a medias con
# nombre de fecha. Si algo falla, se borra el temporal.
cleanup() {
  local rc=$?
  if [[ $rc -ne 0 ]]; then
    rm -rf -- "$TMP"
    log "ERROR: la copia ha fallado (código $rc)." >&2
  fi
}
trap cleanup EXIT
mkdir -p "$TMP/minio"

log "PostgreSQL: pg_dump..."
# Usuario y base salen del propio contenedor; se conecta por el socket local (sin contraseña en ningún sitio).
"${COMPOSE[@]}" exec -T postgres sh -c 'exec pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc' > "$TMP/postgres.dump"
[[ -s "$TMP/postgres.dump" ]] || die "el volcado de PostgreSQL está vacío."
# Comprueba que el volcado es legible.
"${COMPOSE[@]}" exec -T postgres pg_restore --list < "$TMP/postgres.dump" > /dev/null \
  || die "el volcado de PostgreSQL no es válido."

log "MinIO: mirror de $BACKUP_BUCKETS..."
mc_setup
for bucket in $BACKUP_BUCKETS; do
  mkdir -p "$TMP/minio/$bucket"
  mc_run rw "$TMP/minio" mirror --quiet --overwrite "src/$bucket" "/data/$bucket" >/dev/null
done

# mc crea los objetos con 644/755: se fuerzan 600/700 (el directorio padre ya es 700, pero así es explícito).
find "$TMP" -type d -exec chmod 700 {} +
find "$TMP" -type f -exec chmod 600 {} +

mv -- "$TMP" "$FINAL"
log "Copia creada: $FINAL ($(du -sh "$FINAL" | cut -f1))"

# Retención: solo se miran los directorios de BACKUP_DIR con nombre de fecha (AAAAMMDDTHHMMSSZ); nada más se toca.
CUTOFF="$(date -u -d "-$BACKUP_RETENTION_DAYS days" +%Y%m%dT%H%M%SZ)"
for dir in "$BACKUP_DIR"/*/; do
  dir="${dir%/}"
  name="${dir##*/}"
  [[ -d "$dir" && ! -L "$dir" ]] || continue
  [[ "$name" =~ ^[0-9]{8}T[0-9]{6}Z$ ]] || continue
  if [[ "$name" < "$CUTOFF" ]]; then
    log "Retención: borrando $name (más de $BACKUP_RETENTION_DAYS días)."
    rm -rf -- "$dir"
  fi
done
log "Copia terminada."
