#!/bin/sh
# نسخة احتياطية واحدة لقاعدة مفتاح (pg_dump مضغوط بتنسيق custom) مع بصمة SHA-256
set -eu
OUT=${BACKUP_DIR:-/backups}
TS=$(date -u +%Y%m%dT%H%M%SZ)
mkdir -p "$OUT/$TS"
pg_dump -Fc -d "${PGDATABASE:-miftah_biz}" -f "$OUT/$TS/miftah_biz.dump"
( cd "$OUT/$TS" && sha256sum * > SHA256SUMS )
echo "$TS" > "$OUT/LATEST"
find "$OUT" -mindepth 1 -maxdepth 1 -type d -mtime +"${BACKUP_KEEP_DAYS:-14}" -exec rm -rf {} +
echo "backup ok $TS $(du -sh "$OUT/$TS" | cut -f1)"
