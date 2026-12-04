#!/bin/sh
# استرجاع فعلي (يستبدل قاعدة مفتاح): أوقف api أولًا، ثم:
#   docker compose stop api && docker compose exec backup sh /ops/restore.sh 20261204T030000Z --yes && docker compose start api
set -eu
OUT=${BACKUP_DIR:-/backups}
TS=${1:?usage: restore.sh <TIMESTAMP|LATEST> --yes}
[ "$TS" = "LATEST" ] && TS=$(cat "$OUT/LATEST")
[ "${2:-}" = "--yes" ] || { echo "أضف --yes للتأكيد: سيُستبدل محتوى ${PGDATABASE:-miftah_biz}"; exit 2; }
DIR="$OUT/$TS"
( cd "$DIR" && sha256sum -c SHA256SUMS >/dev/null ) || { echo "checksum mismatch"; exit 1; }
DB=${PGDATABASE:-miftah_biz}
# نسخة أمان من الحالة الحالية قبل الاستبدال
SAFE="$OUT/pre-restore-$(date -u +%Y%m%dT%H%M%SZ).dump"; pg_dump -Fc -d "$DB" -f "$SAFE"; echo "safety copy: $SAFE"
psql -qd postgres -c "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '$DB' AND pid <> pg_backend_pid()" >/dev/null
psql -qd postgres -c "DROP DATABASE \"$DB\"" -c "CREATE DATABASE \"$DB\""
pg_restore --no-owner -d "$DB" "$DIR/miftah_biz.dump"
echo "RESTORED $DB from $TS"
