#!/usr/bin/env bash
# Save the running local compose Postgres to ./backups for restore-db on another machine.
set -euo pipefail

SOURCE_HOST="${SOURCE_HOST:-postgres}"
SOURCE_PORT="${SOURCE_PORT:-5432}"
SOURCE_DB="${SOURCE_DB:-initiative_scoping}"
SOURCE_USER="${SOURCE_USER:-postgres}"
SOURCE_PASSWORD="${SOURCE_PASSWORD:-devpass}"
BACKUP_DIR="${BACKUP_DIR:-/backups}"

if [[ $# -gt 1 ]]; then
  echo "Usage: docker compose run --rm backup-db [filename.dump]" >&2
  exit 1
fi
name="${1:-local-$(date -u +%Y%m%d-%H%M%S).dump}"
name="${name#backups/}"
if [[ "$name" == */* || "$name" != *.dump || "$name" == .dump ]]; then
  echo "Use a filename ending in .dump (no subdirectories); it will be written in ./backups." >&2
  exit 1
fi
dump="$BACKUP_DIR/$name"
if [[ -e "$dump" ]]; then
  echo "Snapshot already exists: $name. Choose a different filename; nothing was overwritten." >&2
  exit 1
fi
if ! pg_isready -h "$SOURCE_HOST" -p "$SOURCE_PORT" -U "$SOURCE_USER" -d "$SOURCE_DB" -t 5 -q; then
  echo "Postgres is not ready at $SOURCE_HOST:$SOURCE_PORT. Start it with: docker compose up -d postgres, then wait for it to be healthy." >&2
  exit 1
fi

mkdir -p "$BACKUP_DIR"
partial="$(mktemp "$BACKUP_DIR/.local-backup.XXXXXX")"
trap 'rm -f "$partial"' EXIT
printf '\n==> Backing up %s from %s:%s\n' "$SOURCE_DB" "$SOURCE_HOST" "$SOURCE_PORT"
SOURCE_HOST="$SOURCE_HOST" SOURCE_PORT="$SOURCE_PORT" SOURCE_DB="$SOURCE_DB" \
  SOURCE_USER="$SOURCE_USER" SOURCE_PASSWORD="$SOURCE_PASSWORD" dump-db "$partial"
chmod 0644 "$partial"
mv -n "$partial" "$dump"
if [[ -e "$partial" ]]; then
  echo "Snapshot already exists: $name. Choose a different filename; nothing was overwritten." >&2
  exit 1
fi
printf '\n==> Saved ./backups/%s. Copy it to the destination backups/ folder and run: docker compose run --rm restore-db (newest snapshot), or pass its quoted filename.\n' "$name"
