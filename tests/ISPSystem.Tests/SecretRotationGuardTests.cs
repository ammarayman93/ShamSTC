using System;
using System.IO;
using System.Linq;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// عقودُ Scripts/rotate-secrets.sh (#255). الأسرارُ السبعةُ معروفةٌ من تاريخِ
    /// git العامِّ، فالواجبُ تدويرٌ لا حذفٌ: والقيودُ الثلاثةُ التي تجعلُ التدويرَ
    /// آمناً تُقرأُ من النصِّ لا من الحُسنِ ظنٍّ — وإلا كانَ نصفُ تدويرٍ أو طباعةُ
    /// سرٍّ على الشاشةِ كلفةُ انقطاعٍ أو تسريبٍ جديدٍ.
    /// </summary>
    public class SecretRotationGuardTests
    {
        private static string Script()
        {
            var path = Path.Combine(RepositoryRoot(), "Scripts", "rotate-secrets.sh");
            Assert.True(File.Exists(path), "سكربتُ التدويرِ مفقودٌ — العقدُ يُختبرُ على ملفٍ لم يُكتَبْ.");
            return File.ReadAllText(path);
        }

        [Fact]
        public void RotateScript_RefusesToChangeAnythingWithoutApply()
        {
            var s = Script();
            Assert.Contains("--apply", s, StringComparison.Ordinal);

            var gate = s.IndexOf("[ \"$APPLY\" != true ]", StringComparison.Ordinal);
            Assert.True(gate >= 0, "لا بوابةَ جفافٍ — السكربتُ يلمسُ الإنتاجَ بمجردِ تشغيلِه.");

            var firstWrite = s.IndexOf("cp .env \"$BAK\"", StringComparison.Ordinal);
            Assert.True(firstWrite > gate,
                "أولُ كتابةٍ تسبقُ بوابةَ الجفافِ: بلا --apply يُبدَّلُ شيءٌ رغمَ أنَّ الشاشَةَ تقولُ جفافاً.");
        }

        [Fact]
        public void RotateScript_NeverEchoesASecretValue()
        {
            // قيمةٌ تدخلُ echo عبرَ $( ) تعني أنَّ السرَّ الجديدَ سيُطبعُ على الشاشةِ
            // ويُسقَطُ في سجلِّ الجلسةِ — وهو عينُ ما يُفرَّغُ منه التاريخُ أصلاً.
            var found = Script().Split('\n')
                .Select((line, i) => new { line, i })
                .Where(x => x.line.TrimStart().StartsWith("echo", StringComparison.Ordinal)
                            && x.line.Contains("$(", StringComparison.Ordinal))
                .Select(x => x.i + 1)
                .ToList();
            Assert.True(found.Count == 0,
                $"سطرُ echo في Scripts/rotate-secrets.sh:{string.Join("، ", found)} يستبدلُ أمراً داخلَ النصِّ — فالسرُّ يُطبعُ. اطبعِ الاسمَ والطولَ فقط.");
        }

        [Fact]
        public void RotateScript_AltersMysqlUsersBeforeWritingEnv()
        {
            var s = Script();
            // الترويسةُ تذكرُ ALTER USER وصفاً، فقياسُ الترتيبِ على أولِ ظهورٍ اسميٍّ
            // يُثبتُ شيئاً عن التعليقِ لا عن التنفيذِ — العبارةَ نفسَها تُطلبُ.
            var alter = s.IndexOf("ALTER USER '$1'@'%'", StringComparison.Ordinal);
            var putRoot = s.IndexOf("put DB_ROOT_PASSWORD", StringComparison.Ordinal);
            Assert.True(alter >= 0 && putRoot >= 0, "لا ALTER USER أو لا put للسرِّ — ترتيبُ التدويرِ غيرُ مثبتٍ.");
            Assert.True(alter < putRoot,
                ".env تُكتَبُ قبلَ ALTER USER: حاويةُ mysql القائمةُ لا تقرأُ MYSQL_ROOT_PASSWORD إلا عندَ أوَّلِ تهيئةٍ، فتبقى على القديمِ ويفشلُ فحصُ الصحةِ.");
        }

        [Fact]
        public void RotateScript_KeepsTheRadiusSecretInsideTheDatabaseColumnCap()
        {
            // nas.secret عمودٌ varchar(60): توليدٌ أطولُ يُرفضُ عندَ تسجيلِ كلِّ راوترٍ.
            var s = Script();
            var gen = s.Split('\n').First(l => l.TrimStart().StartsWith("gen()", StringComparison.Ordinal));
            Assert.Contains("hex 24", gen, StringComparison.Ordinal);
            Assert.DoesNotContain("hex 32", gen, StringComparison.Ordinal);
        }

        [Fact]
        public void RotateScript_DoesNotEndAFunctionOnAFailedTest()
        {
            // هذا هو فشلُ الإنتاجِ الحقيقيُّ: [ "$1" = root ] && ... كآخرِ عبارةٍ في
            // alter_mysql يُرجعُ 1 لكلِّ مستخدمٍ ليسَ جذراً، وset -eu يقتلُ السكربتَ
            // بعدَ ALTER USER مباشرةً وقبلَ put — فتبقى القاعدةُ على الجديدِ و.env على القديمِ.
            var lines = Script().Split('\n').Select(l => l.TrimStart()).ToList();
            var offenders = Enumerable.Range(0, lines.Count)
                .Where(i => lines[i].StartsWith("[", StringComparison.Ordinal)
                            && lines[i].Contains("] &&", StringComparison.Ordinal)
                            && i + 1 < lines.Count && lines[i + 1] == "}")
                .Select(i => i + 1)
                .ToList();
            Assert.True(offenders.Count == 0,
                $"سطرٌ في Scripts/rotate-secrets.sh:{string.Join("، ", offenders)} يُنهي دالّاً على اختبارٍ فاشلٍ — set -eu يقطعُ التدويرَ في منتصفِه. استعملِ if/then.");
        }

        [Fact]
        public void RotateScript_RotatesRootOnlyAfterItsConsumersAreRecreated()
        {
            var s = Script();
            // الجذرُ يقرؤُهُ فحصُ صحةِ isp_mysql من إعدادِ الحاويةِ، وbackend تنتظرُ
            // service_healthy: لو دُرِّوَ قبلَ إعادةِ الخَلقِ لصارتِ القاعدةُ unhealthy
            // في منتصفِ التدويرِ ولتوقّفَ كلُّ up -d بعدَهُ.
            var loop = s.IndexOf("for svc in redis backend radius;", StringComparison.Ordinal);
            var alterRoot = s.IndexOf("alter_mysql root", StringComparison.Ordinal);
            var recreateMysql = s.IndexOf("--force-recreate mysql", StringComparison.Ordinal);
            Assert.True(loop >= 0 && alterRoot >= 0 && recreateMysql >= 0,
                "لم يعدِ التدويرُ redis ← backend ← radius ثمَّ الجذرُ وإعادةُ خَلقِ mysql بعدَهُ.");
            Assert.True(loop < alterRoot, "جذرٌ يُدوَّرُ قبلَ إعادةِ خَلقِ ما يعتمدُ على القاعدةِ.");
            Assert.True(alterRoot < recreateMysql, "جذرٌ دُرِّوَ بلا إعادةِ خَلقٍ للحاويةِ: فحصُ صحةٍ ميتٌ وisp_mysql unhealthy.");
        }

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
                directory = directory.Parent;
            Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
            return directory.FullName;
        }
    }
}
