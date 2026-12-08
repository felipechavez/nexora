#!/usr/bin/env bash
# shellcheck disable=SC2016  # los scripts de sh que se pasan a "sql" van entre comillas simples a propósito: se expanden en el contenedor
# Restaura una copia hecha por infra/backup.sh: PostgreSQL (pg_restore) y los buckets de MinIO (mc mirror).
# Uso: infra/restore.sh [--yes] <copia>
#   <copia>  nombre de la copia (AAAAMMDDTHHMMSSZ, dentro de BACKUP_DIR) o ruta de su directorio.
#   --yes    no pide confirmación (uso no interactivo).
# SUSTITUYE los datos actuales de PostgreSQL y de los buckets (también borra los objetos que no estén en la copia).
# PostgreSQL: la copia se restaura en una base temporal (<db>_restore) con la API en marcha; solo si termina bien se
# para la API y se intercambian los nombres. La base anterior se conserva como <db>_prev_<fecha> (ver PRODUCCION.md).
# La base queda exactamente como en la copia (no quedan tablas posteriores a ella). La API se vuelve a arrancar al final.
set -euo pipefail

# shellcheck source=backup-common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/backup-common.sh"

YES=0
SOURCE=""
for arg in "$@"; do
  case "$arg" in
    --yes) YES=1 ;;
    -*) die "opción desconocida: $arg" ;;
    *) [[ -z "$SOURCE" ]] || die "solo se admite una copia."; SOURCE="$arg" ;;
  esac
done
[[ -n "$SOURCE" ]] || die "uso: infra/restore.sh [--yes] <copia>"
load_config

if [[ "$SOURCE" == */* ]]; then COPY="${SOURCE%/}"; else COPY="$BACKUP_DIR/$SOURCE"; fi
[[ -d "$COPY" ]] || die "no existe la copia $COPY."
[[ -s "$COPY/postgres.dump" ]] || die "$COPY no contiene postgres.dump: no es una copia válida."
COPY="$(cd "$COPY" && pwd)"

mkdir -p "$BACKUP_DIR"
acquire_lock

# Validación previa, antes de tocar nada (la API sigue en marcha).
"${COMPOSE[@]}" up -d --no-deps --wait postgres minio
"${COMPOSE[@]}" exec -T postgres pg_restore --list < "$COPY/postgres.dump" > /dev/null   || die "el volcado $COPY/postgres.dump no es válido o está truncado. No se ha tocado nada."
[[ -d "$COPY/minio" ]] || die "$COPY no contiene el directorio minio. No se ha tocado nada."
for bucket in $BACKUP_BUCKETS; do
  [[ -d "$COPY/minio/$bucket" ]] || die "falta minio/$bucket en la copia. No se ha tocado nada."
done
for dir in "$COPY"/minio/*/; do
  [[ -d "$dir" ]] || continue
  name="$(basename "$dir")"
  [[ "$name" =~ ^[a-z0-9][a-z0-9.-]*$ ]] || die "nombre de bucket no válido en la copia: $name. No se ha tocado nada."
done

log "Copia a restaurar: $COPY"
if [[ $YES -ne 1 ]]; then
  [[ -t 0 ]] || die "sin terminal: usa --yes para confirmar."
  printf 'Esto SUSTITUYE los datos actuales de PostgreSQL y MinIO y para la API durante el proceso.
Escribe "restaurar" para continuar: '
  read -r answer
  [[ "$answer" == "restaurar" ]] || die "cancelado."
fi

STAMP="$(date -u +%Y%m%d%H%M%S)"
STAGE=temp-db   # temp-db -> api-parada -> intercambio -> hecho
API_STOPPED=0
SWAPPED=0
MINIO_TOUCHED=0

# sql <script de sh> [args...]: ejecuta un script de sh en el contenedor de PostgreSQL (con $POSTGRES_USER y $POSTGRES_DB).
# Los nombres de base son identificadores sin comillas especiales: $POSTGRES_DB, ${POSTGRES_DB}_restore y ${POSTGRES_DB}_prev_<fecha>.
sql() { "${COMPOSE[@]}" exec -T postgres sh -c "$1" _ "${@:2}"; }

# Estado real de las bases tras un fallo en el intercambio: original | swapped | unknown (consulta a PostgreSQL).
db_state() {
  local dbs
  dbs="$(sql 'psql -U "$POSTGRES_USER" -d postgres -Atc "SELECT datname FROM pg_database"' 2>/dev/null)" || { echo unknown; return; }
  if grep -q '_restore$' <<< "$dbs"; then echo original
  elif grep -q "_prev_$STAMP\$" <<< "$dbs"; then echo swapped
  else echo unknown; fi
}

cleanup() {
  local rc=$?
  [[ $rc -ne 0 ]] || return 0
  local state=original
  if [[ $SWAPPED -eq 1 ]]; then state=swapped
  elif [[ "$STAGE" == intercambio ]]; then state="$(db_state)"; fi
  if [[ $state == original ]]; then
    sql 'psql -U "$POSTGRES_USER" -d postgres -qc "DROP DATABASE IF EXISTS \"${POSTGRES_DB}_restore\""' >/dev/null 2>&1 || true
  fi
  {
    log "ERROR: la restauración ha fallado en la fase '$STAGE' (código $rc)."
    case "$state" in
      original) log "PostgreSQL: la base original está INTACTA (la restaurada en la temporal se ha descartado)." ;;
      swapped) log "PostgreSQL: el intercambio SE HIZO: la base activa ya es la de la copia (la anterior está en <db>_prev_$STAMP)." ;;
      *) log "PostgreSQL: NO se pudo comprobar el estado de las bases. Revisa con: ${COMPOSE[*]} exec -T postgres psql -U <usuario> -d postgres -c '\l'" ;;
    esac
    if [[ $MINIO_TOUCHED -eq 1 ]]; then
      log "MinIO: PUEDE estar parcial (algún bucket sustituido y otro no) o ya restaurado. NO arranques la API tal cual:"
      log "  la API vería una base y unos adjuntos que no son de la misma copia."
      log "  Recuperación correcta: repite restore.sh con la MISMA copia ($COPY). Es idempotente."
    fi
    if [[ $API_STOPPED -eq 1 ]]; then
      if [[ $MINIO_TOUCHED -eq 1 ]]; then log "La API está PARADA y debe seguir así hasta repetir restore.sh con éxito."
      else log "La API está PARADA. Arráncala con: ${COMPOSE[*]} up -d --wait api  (o repite restore.sh)."; fi
    else
      log "La API no se llegó a parar."
    fi
  } >&2
}
trap cleanup EXIT

log "PostgreSQL: restaurando en una base temporal (la API sigue en marcha)..."
sql 'psql -U "$POSTGRES_USER" -d postgres -qc "DROP DATABASE IF EXISTS \"${POSTGRES_DB}_restore\"" -c "CREATE DATABASE \"${POSTGRES_DB}_restore\""'
# --single-transaction + --exit-on-error: o se restaura todo o falla. --no-owner evita depender de los roles del origen.
"${COMPOSE[@]}" exec -T postgres sh -c   'exec pg_restore -U "$POSTGRES_USER" -d "${POSTGRES_DB}_restore" --no-owner --single-transaction --exit-on-error'   < "$COPY/postgres.dump"

STAGE=api-parada
log "Parando la API..."
API_STOPPED=1
"${COMPOSE[@]}" stop api

STAGE=minio
MINIO_TOUCHED=1
log "MinIO: mirror hacia los buckets..."
mc_setup
for dir in "$COPY"/minio/*/; do
  [[ -d "$dir" ]] || continue
  bucket="$(basename "$dir")"
  mc_run ro "$COPY/minio" mb --quiet --ignore-existing "src/$bucket"
  mc_run ro "$COPY/minio" mirror --quiet --overwrite --remove "/data/$bucket" "src/$bucket" >/dev/null
done

STAGE=intercambio
log "PostgreSQL: intercambiando la base (la anterior queda como <db>_prev_$STAMP)..."
# Con la API parada no debería haber conexiones; las que queden se cierran. El renombrado es transaccional.
sql 'psql -U "$POSTGRES_USER" -d postgres -v ON_ERROR_STOP=1 -q --single-transaction   -c "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '"'"'$POSTGRES_DB'"'"' AND pid <> pg_backend_pid()"   -c "ALTER DATABASE \"$POSTGRES_DB\" RENAME TO \"${POSTGRES_DB}_prev_$1\""   -c "ALTER DATABASE \"${POSTGRES_DB}_restore\" RENAME TO \"$POSTGRES_DB\"" >/dev/null' "$STAMP"
SWAPPED=1

STAGE=api
log "Arrancando la API..."
"${COMPOSE[@]}" up -d --wait api
STAGE=hecho
log "Restauración terminada. La base anterior se conserva como <db>_prev_$STAMP (ver PRODUCCION.md para borrarla)."
