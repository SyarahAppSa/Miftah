#!/bin/sh
# اختبار الاسترجاع: آخر نسخة (أو المحددة) تُسترجع في قاعدة مؤقتة، ثم نقارن عدد الصفوف بالمصدر
set -eu
OUT=${BACKUP_DIR:-/backups}
TS=${1:-$(cat "$OUT/LATEST")}
DIR="$OUT/$TS"
SRC=${PGDATABASE:-miftah_biz}
TMP="restore_test_$(date +%s)"
( cd "$DIR" && sha256sum -c SHA256SUMS >/dev/null ) || { echo "checksum mismatch in $DIR"; exit 1; }
psql -qd postgres -c "CREATE DATABASE $TMP"
trap 'psql -qd postgres -c "DROP DATABASE IF EXISTS $TMP" >/dev/null' EXIT
pg_restore --no-owner -d "$TMP" "$DIR/miftah_biz.dump"
fail=0
for t in Companies Requests Steps ImportBatches ImportRows Schedules ReportRuns Outbox AiCalls Audit Staff DataProtectionKeys __EFMigrationsHistory; do
  a=$(psql -Atd "$TMP" -c "SELECT count(*) FROM \"$t\"")
  b=$(psql -Atd "$SRC" -c "SELECT count(*) FROM \"$t\"")
  # المصدر قد يزيد بعد لحظة النسخ؛ المسترجع لا يجوز أن يزيد عنه أو يكون فارغًا والمصدر غير فارغ
  if [ "$a" -gt "$b" ] || { [ "$b" -gt 0 ] && [ "$a" -eq 0 ]; }; then echo "MISMATCH $t restored=$a source=$b"; fail=1; else echo "ok $t $a/$b"; fi
done
[ $fail -eq 0 ] && echo "RESTORE TEST PASSED ($TS)" || { echo "RESTORE TEST FAILED"; exit 1; }
