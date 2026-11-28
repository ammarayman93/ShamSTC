#!/usr/bin/env bash
# تشغيل محلي خامل: لالماسي ولا CoA ولا فوترة ولا مساند على الراوتر.
# الاتصال افتراضياً بقاعدة isp_dev9 على المنفذ 3307 (قاعدة تجريب بلا بيانات حقيقية).
# لتجربة نسخة من قاعدة الإنتاج: اضبط ConnectionStrings__DefaultConnection قبل النداء،
# ولا تشغّل هذا السكربت على قاعدة الإنتاج الحية — ExpirationService يكتب عليها كل 5 دقائق.
set -euo pipefail
cd "$(dirname "$0")/.."

export ASPNETCORE_ENVIRONMENT=Development
export MikroTik__Enabled=false
export Telemetry__Enabled=false
export Billing__Enabled=false
export Scheduling__Enabled=false
export Radacct__IndexesEnabled=false
export Radacct__PartitioningEnabled=false
export Backup__CreateDaily=false
export Backup__Encryption__Enabled=false

export ConnectionStrings__DefaultConnection="${ConnectionStrings__DefaultConnection:-Server=127.0.0.1;Port=3307;Database=isp_dev9;User=root;AllowUserVariables=true;Charset=utf8mb4;}"
if [ -z "${Jwt__Key:-}" ]; then
    export Jwt__Key="$(python -c 'import secrets;print(secrets.token_urlsafe(48))')"
fi

echo "خادم خامد على http://localhost:5000/api  (واجهة: http://localhost:5173)"
echo "الموجّه إلى: ${ConnectionStrings__DefaultConnection%%;*}"
exec dotnet run --project ISPSystem.csproj --urls 'http://localhost:5000;http://127.0.0.1:5050'
