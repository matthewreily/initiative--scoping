#!/usr/bin/env bash
set -euo pipefail

PGPASSWORD="${SOURCE_PASSWORD:-}" pg_dump -h "$SOURCE_HOST" -p "$SOURCE_PORT" -U "$SOURCE_USER" -d "$SOURCE_DB" \
  -Fc --no-owner --no-privileges -f "$1"
