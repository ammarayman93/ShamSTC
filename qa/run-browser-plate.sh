#!/usr/bin/env bash
# صفيحةُ المتصفحِ المعزولةُ للتحققِ من الشاشاتِ: قاعدةٌ رمّيّةٌ على خادومِ 3316، ومنصّةٌ
# محليّةٌ بلا منفذٍ خارجيٍّ، ومفاتيحُ DataProtectionُ في مجلدٍ متجاهَلٍ.
# لا تقرأُ قاعدةَ إنتاجٍ ولا تكتبُ فيها، وكلمةُ المرورِ تخرجُ إلى ملفٍ متجاهَلٍ لا إلى الشاشةِ.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ENV_FILE="$ROOT/qa/browser-plate.env"
PORT="${PLATE_PORT:-5050}"
DB_PREFIX="${PLATE_DB:-shamstc_browser_recon}"

[ -f "$ENV_FILE" ] || { echo "لا $ENV_FILE — انسخْهُ من browser-plate.env.example" >&2; exit 2; }

# القيمُ كلُّها تُقرَأُ من ملفِ الصفيحةِ؛ ما يُكتبُ هنا overridesُ المسارِ لا الأسرارِ.
set -a
# shellcheck disable=SC1091
. "$ENV_FILE"
set +a

export ASPNETCORE_URLS="http://localhost:$PORT"
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__DefaultConnection="Server=127.0.0.1;Port=3316;Database=$DB_PREFIX;Uid=root;Pwd=;"
export ConnectionStrings__RadiusConnection="Server=127.0.0.1;Port=3316;Database=${DB_PREFIX}_radius;Uid=root;Pwd=;"
export DataProtection__KeyPath="$ROOT/qa/dpkeys-recon"

mysql --protocol=TCP -h 127.0.0.1 -P 3316 -u root \
  -e "CREATE DATABASE IF NOT EXISTS $DB_PREFIX CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
      CREATE DATABASE IF NOT EXISTS ${DB_PREFIX}_radius CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;" >/dev/null

cd "$ROOT"
echo "plate=$DB_PREFIX url=http://localhost:$PORT (log only, no secrets)"
exec dotnet run --no-launch-profile
