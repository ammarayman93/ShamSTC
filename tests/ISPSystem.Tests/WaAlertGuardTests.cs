using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// عقدُ قناةِ الإنذارِ التشغيليِّ: <c>wa-bridge/bridge.py</c> و
    /// <c>wa-bridge/notify_cli.py</c> و<c>wa-bridge/Dockerfile</c> و
    /// <c>Scripts/notify-wa.sh</c> و<c>Scripts/cert-expiry-check.sh</c> و
    /// <c>Scripts/disk-check.sh</c> و<c>Scripts/check-radius-rejects.sh</c> و
    /// <b>docker-compose.yml</b> ودليلُ الجدولةِ.
    /// البابُ يمسُّ عالَمَينِ لا واحدَ (رقمُ مشغّلٍ في واتسابٍ، وشهادةٌ وقرصٌ ورفضٌ على
    /// المضيفِ)، ولا اختبارَ وحدةٍ آخرَ يراهُ: إذا اتَّسَعت قائمةُ مَن يُنذِر، أو صارَ
    /// القرارُ على ترويسةٍ بدلَ عنوانِ الاتصالِ، أو تُرِكَ جسمُ الطلبِ في الشبكةِ قبلَ
    /// الردِّ، أو سرَبَ رقمُ المشغّلِ في مخرَجٍ — فالنظامُ يبقى أخضرَ والإنذاراتُ
    /// تسقطُ صامتةً أو تُفتَحُ باباً. لذلكَ تُقرأُ هنا الملفاتُ المصدريّةُ نفسها.
    /// </summary>
    public class WaAlertGuardTests
    {
        private static string RepoFile(params string[] parts)
        {
            var pieces = new List<string> { RepositoryRoot() };
            pieces.AddRange(parts);
            var path = Path.Combine(pieces.ToArray());
            Assert.True(File.Exists(path), $"لم يُقرَأْ {string.Join("/", parts)} — عقدُ الإنذارِ بلا مرجعٍ.");
            return File.ReadAllText(path);
        }

        private static string Bridge() => RepoFile("wa-bridge", "bridge.py");

        /// <summary>
        /// جسمُ دالةٍ بايثونيةٍ سطرٌ سطرٍ: التعريفُ قد يكونُ داخلَ صنفٍ (منزاحاً
        /// بأربعةٍ) أو في الملفِ (بلا إزاحةٍ)، والجسمُ ما كانَ أكثرَ إزاحةً منهُ.
        /// </summary>
        private static string FunctionBody(string source, string name)
        {
            var lines = source.Replace("\r\n", "\n").Split('\n');
            var pattern = new Regex(@"^(?<ind>[ \t]*)(?:async\s+)?def\s+" + Regex.Escape(name) + @"\s*\(");
            var start = -1;
            var indent = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                var m = pattern.Match(lines[i]);
                if (!m.Success) continue;
                start = i;
                indent = m.Groups["ind"].Value.Length;
                break;
            }
            Assert.True(start >= 0, $"الدالةُ «{name}» غيرُ موجودةٍ في الجسرِ — البابُ تغيّرَ اسمُهُ أو زالَ.");
            var body = new List<string> { lines[start] };
            foreach (var line in lines.Skip(start + 1))
            {
                if (line.Trim().Length == 0) { body.Add(line); continue; }
                if (line.Length - line.TrimStart().Length <= indent) break;
                body.Add(line);
            }
            return string.Join("\n", body);
        }

        // ── بابُ /notify: مَن يقفُ خلفَ الطلبِ ────────────────────────────────

        [Fact]
        public void DoorDecidesOnSocketAddressNeverOnForwardedHeaders()
        {
            // الدرسُ نفسُهُ في البندِ 250: النصُّ الذي يرسلُهُ العميلُ في ترويسةٍ
            // «زائراً محليّاً» يفتحُ بابَ الإنذارِ لكلِّ من يعرفُ عنوانَ الحافظةِ.
            var source = Bridge();
            Assert.Contains("self.client_address[0]", source, StringComparison.Ordinal);
            Assert.Contains("def _peer_allowed(peer):", source, StringComparison.Ordinal);

            var read = Regex.Matches(source, @"self\.headers\.get\(\s*""([^""]+)""")
                .Cast<Match>()
                .Select(m => m.Groups[1].Value)
                .Distinct()
                .ToList();
            Assert.True(read.Count > 0, "لا ترويسةَ تُقرَأُ في الجسرِ — اختلَّ العقدُ الذي يُقرأُ عليهِ هذا الحارسُ.");
            var forged = read.Where(h => h.StartsWith("X-", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.True(forged.Count == 0,
                "الجسرُ يقرأُ ترويسةَ وكيلٍ (" + string.Join("، ", forged) + "): قرارُ البابِ يجبُ أنْ " +
                "يُبنى على عنوانِ الاتصالِ، فأيُّ عميلٍ يستطيعُ كتابةَ هذهِ الترويسةِ.");
            Assert.Equal(new[] { "Authorization", "Content-Length" }, read.OrderBy(h => h, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void AlertCeilingsAreSeparateFromCustomerPacing()
        {
            // صمتُ بابِ الإنذارِ أسوأُ من تأخيرِ رسالةِ ترحيبٍ: سقفُ المشغّلِ اليوميُّ
            // (200) وفجواتُ المستوياتِ ملكُ /notify وحدَهُ، ولا يُقرَأُ فيهما عدّادُ
            // المشتركين، وإلا غلَّ بطءُ الإيقاعِ عَنَ أيُّ عطلٍ عن المشغّلِ.
            var source = Bridge();
            foreach (var key in new[]
                     {
                         "WA_NOTIFY_DAILY_MAX", "WA_NOTIFY_GAP_CRITICAL", "WA_NOTIFY_GAP_WARNING",
                         "WA_NOTIFY_GAP_INFO", "WA_NOTIFY_DEDUPE_SECONDS", "WA_NOTIFY_NETS", "WA_ADMIN_NUMBER"
                     })
            {
                Assert.Contains(key, source, StringComparison.Ordinal);
            }

            var block = FunctionBody(source, "_notify_block_reason");
            Assert.DoesNotContain("DAILY_MAX", block.Replace("NOTIFY_DAILY_MAX", ""), StringComparison.Ordinal);
            Assert.DoesNotContain("_customer_cap_hit", block, StringComparison.Ordinal);
        }

        [Fact]
        public void AlertSlotIsReservedAtTheDoorNotAtDelivery()
        {
            // العشرةُ طلباتٍ في ثانيةٍ واحدةٍ تعبرُ قبلَ أن يفرغَ العاملُ للأولِ، فلو
            // حُسِبَ السقفُ عندَ التسليمِ لمرَّ ضعفُهُ. والرفضُ يجبُ أن يُرجِعَ الحجزَ.
            var source = Bridge();
            var notify = FunctionBody(source, "_notify");
            Assert.Contains("_notify_today += 1", notify, StringComparison.Ordinal);
            Assert.True(notify.IndexOf("_notify_today += 1", StringComparison.Ordinal) <
                        notify.IndexOf("_queue.append", StringComparison.Ordinal),
                "حجزُ سقفِ الإنذاراتِ صارَ بعدَ دفعِ الطلبِ إلى الطابورِ: السقفُ يُقرَأُ في التزاحمِ " +
                "لا بعدَ التسليمِ، فيجبُ أن يسبقَ الإدراجَ.");
            Assert.Contains("_notify_today = max(0, _notify_today - 1)", FunctionBody(source, "_worker"), StringComparison.Ordinal);
            // الفجوةُ مستردةٌ معَها: لو بقيَ وقتُ المحاولةِ الفاشلةِ لسكتَ مستوى
            // «warning» عشرَ دقائقَ عن كلِّ عطلٍ آخرَ، لا عن النصِّ الذي فشلَ وحدَهُ.
            Assert.Contains("prev_last", FunctionBody(source, "_worker"), StringComparison.Ordinal);
            Assert.Contains("prev_last", notify, StringComparison.Ordinal);
        }

        [Fact]
        public void HealthPayloadReportsPresenceNotTheNumber()
        {
            // /health مجهولٌ للدخولِ في compose وفحصُ الحاويةٍ يستدعيهِ: رقمُ المشغّلِ
            // فيه لو ظهَرَ صارَ هدفاً يُرسَلُ إليهِ، والحالةُ تُخبَرُ لا تُرسَلُ.
            var health = FunctionBody(Bridge(), "do_GET");
            Assert.Contains("admin_number_set", health, StringComparison.Ordinal);
            Assert.Contains("alerts_daily_max", health, StringComparison.Ordinal);
            var leaked = Regex.Matches(health, @"ADMIN_NUMBER(?!\s*,\s*$)")
                .Cast<Match>()
                .Where(m => !health[Math.Max(0, m.Index - 12)..m.Index].Contains("bool(", StringComparison.Ordinal))
                .Select(m => m.Value)
                .ToList();
            Assert.True(leaked.Count == 0,
                "رقمُ المشغّلِ يظهَرُ خاماً في /health (" + leaked.Count + " موضعاً) — الفحصُ العامُ " +
                "لا يُعلنُ رقماً، بل يُعلنُ أنَّ الرقمَ مضبوطٌ أم لا.");
        }

        // ── جسمُ الطلبِ: الردُّ يجبُ أن يصلَ ─────────────────────────────────

        [Fact]
        public void EveryRejectPathDrainsTheDeclaredBody()
        {
            // تُرِكَ الجسمُ في الشبكةِ وأُغلِقَ المِقبَسُ → ويندوزُ يبعثُ RSTاً مكانَ
            // الردِّ، فيرى صاحبُ الفحصِ «انقطعتِ الصلةُ» بدلَ سببِ الرفضِ العربيِّ.
            var json = FunctionBody(Bridge(), "_json");
            Assert.Contains("self._drain()", json, StringComparison.Ordinal);
            Assert.Contains("_body_read", json, StringComparison.Ordinal);

            var drain = FunctionBody(Bridge(), "_drain");
            Assert.Contains("self.DISCARD_MAX", drain, StringComparison.Ordinal);
            Assert.Contains("self.rfile.read(", drain, StringComparison.Ordinal);

            var read = FunctionBody(Bridge(), "_read_json");
            Assert.Contains("_body_read = True", read, StringComparison.Ordinal);
            // القراءةُ محكومةٌ بسقفٍ: حاويةٌ بـ96 MiB تموتُ من سطرٍ واحدٍ ي يعلن 2 GB.
            Assert.Contains("self.REQ_BODY_MAX", read, StringComparison.Ordinal);
        }

        // ── الطريقُ من المضيفِ إلى الحاويةِ ──────────────────────────────────

        [Fact]
        public void ClientIsBakedIntoTheBridgeImageAndReadsTokenFromEnv()
        {
            var dockerfile = RepoFile("wa-bridge", "Dockerfile");
            Assert.Matches(@"COPY\s+.*notify_cli\.py", dockerfile);

            var client = RepoFile("wa-bridge", "notify_cli.py");
            Assert.Contains("http://127.0.0.1:", client, StringComparison.Ordinal);
            Assert.Contains("os.environ.get(\"BRIDGE_TOKEN\"", client, StringComparison.Ordinal);
            // التوكنُ في argv = توكنٌ في ps وفي سجلِّ cron وفي تاريخِ الطرفيةِ.
            Assert.DoesNotContain("argv[2]", client, StringComparison.Ordinal);
        }

        [Fact]
        public void BridgePublishesNoHostPortAndComposePassesTheKeys()
        {
            var compose = RepoFile("docker-compose.yml");
            var block = ServiceBlock(compose, "wa-bridge");
            Assert.Contains("container_name: isp_wa_bridge", block, StringComparison.Ordinal);
            Assert.False(Regex.IsMatch(block, @"^\s+ports:", RegexOptions.Multiline),
                "منفذٌ منشورٌ لجسرِ واتسابِ: البابُ كانَ داخليّاً، ونشرُهُ يستدعي قائمةَ شبكاتٍ " +
                "أوسعَ من حلقةِ الوصولِ — الإنذارُ يدخلُ من docker exec لا من المضيفِ.");

            foreach (var key in new[] { "WA_ADMIN_NUMBER", "WA_NOTIFY_DAILY_MAX", "WA_NOTIFY_NETS", "WA_NOTIFY_DEDUPE_SECONDS" })
            {
                Assert.Contains(key, block, StringComparison.Ordinal);
            }
            foreach (var match in Regex.Matches(block, @"^\s+WA_[A-Z_]+:\s+\$\{(?<v>[A-Z_]+):-", RegexOptions.Multiline)
                         .Cast<Match>()
                         .Where(m => m.Groups["v"].Value != "WA_ADMIN_NUMBER"))
            {
                Assert.Contains(match.Groups["v"].Value + "=", RepoFile(".env.example"), StringComparison.Ordinal);
            }
        }

        [Fact]
        public void HostNotifierCarriesNoSecretAndFailsLoudly()
        {
            var script = RepoFile("Scripts", "notify-wa.sh");
            Assert.Contains("docker exec -i", script, StringComparison.Ordinal);
            Assert.Contains("docker inspect", script, StringComparison.Ordinal);
            Assert.DoesNotContain("Bearer", script, StringComparison.Ordinal);
            Assert.DoesNotContain("-e BRIDGE_TOKEN", script, StringComparison.Ordinal);
            // الجسرُ متوقفٌ = الإنذارُ لم يبلغْ أحداً: السكربتُ يصرخُ ولا يرجعُ صامتاً.
            var withoutBridge = Regex.IsMatch(script, @"غيرُ عاملةٍ.*exit 1", RegexOptions.Singleline);
            Assert.True(withoutBridge,
                "سكربتُ المضيفِ لم يعُدْ يفرِّقُ بينَ «الجسرُ رافضٌ» و«الجسرُ غيرُ موجودٍ» — " +
                "الفحصُ الذي لا يصلُ يجبُ أن يُرىَ مفشولاً لا ناجحاً.");
            Assert.Contains("notify_cli.py", script, StringComparison.Ordinal);
        }

        [Fact]
        public void ChecksReadTheLiveWorldAndNeverDelete()
        {
            var cert = RepoFile("Scripts", "cert-expiry-check.sh");
            // ملفُ Caddy على القرصِ شهادةٌ حيّةٌ وقد يرى المشتركُ القديمةَ على البابِ.
            Assert.Contains("openssl s_client -connect", cert, StringComparison.Ordinal);
            Assert.Contains("notify-wa.sh", cert, StringComparison.Ordinal);
            Assert.Contains("CERT_WARN_DAYS", cert, StringComparison.Ordinal);
            Assert.Contains("CERT_CRIT_DAYS", cert, StringComparison.Ordinal);
            // تعذّرَ القياسُ إنذارٌ لا تجاهلٌ: الصمتُ أسوأُ من رسالةٍ خطأٍ.
            Assert.True(Regex.IsMatch(cert, @"تعذّرَ قراءةُ شهادةِ TLS[\s\S]{0,200}critical"),
                "الفحصُ لم يعُدْ يرفعُ «حرجاً» حين لا يقرأُ شهادةً — المنفذُ الساكتُ هو " +
                "الحالُ الذي يحتاجُ مشغّلاً يقظاً، لا سطراً في سجلٍ لا يقرؤهُ أحدٌ.");

            var disk = RepoFile("Scripts", "disk-check.sh");
            Assert.Contains("df -Pi", disk, StringComparison.Ordinal);   // عقدُ inodes تُملأُ والقرصُ فارغٌ
            Assert.Contains("DISK_WARN_PERCENT", disk, StringComparison.Ordinal);
            Assert.Contains("DISK_CRIT_PERCENT", disk, StringComparison.Ordinal);
            Assert.Contains("notify-wa.sh", disk, StringComparison.Ordinal);
            var hands = new[] { @"^\s*rm\s", @"^\s*unlink\s", "docker system prune", "truncate -s", "> /var/lib" };
            var hits = hands.Where(p => Regex.IsMatch(disk, p, RegexOptions.Multiline)).ToList();
            Assert.True(hits.Count == 0,
                "فحصُ القرصِ لامستْ يَدُهُ شيئاً (" + string.Join("، ", hits) + "): هو عينٌ لا يدٌ — " +
                "ما يُحذَفُ يُختارُ في docs/runbooks/backup-restore.md لا من cron يجرى بلا شاهدٍ.");
        }

        // ── أ.10: مَن يرفُضُ، وبأيِّ صنفٍ يُنبَّهُ ───────────────────────────

        [Fact]
        public void RejectProbeGatesOnClassesNotOnTheRawTotal()
        {
            // عتبةُ المالكِ الحرفيةُ (ألفُ رفضٍ/ساعةٍ) تُتجاوَزُ كلَّ ساعةٍ اليومَ: قيسَ
            // 2026-12-21 **2,478 رفضاً في 60 دقيقةً**، جُلُّها اشتراكٌ منتهٍ يُعيدُ الطلبَ.
            // فمن جعلَ المجموعَ بوّابةً أكلَ رصيدَ الإنذاراتِ اليوميَّ (200) وسكِتَ عن
            // العطلِ الحقيقيِّ — وهو ثمانيةُ رفضاتٍ لحساباتٍ ساريةِ التاريخِ.
            var script = RepoFile("Scripts", "check-radius-rejects.sh");
            foreach (var key in new[]
                     {
                         "WINDOW_MINUTES", "REJECT_WARN", "REJECT_CRIT", "VALID_REJECT_WARN",
                         "VALID_REJECT_CRIT", "UNKNOWN_NAME_WARN", "UNKNOWN_NAME_CRIT", "WA_NOTIFY"
                     })
            {
                Assert.Contains(key, script, StringComparison.Ordinal);
            }

            // المصدرُ جدولٌ لا سجلٌّ يدورُ أو يمتلئُ قرصَهُ: عدٌّ من `radpostauth` بنافذةٍ.
            Assert.Contains("from radpostauth", script, StringComparison.Ordinal);
            Assert.Contains("now() - interval ${window} minute", script, StringComparison.Ordinal);

            // الأصنافُ الأربعةُ في تمريرةٍ واحدةٍ: بطاقةٌ ترفضُ صراحةً، ومنتهٍ، ومجهولٌ، وسارٍ.
            Assert.Contains("substring_index(username,'@',1)", script, StringComparison.Ordinal);
            Assert.Contains("value='Reject'", script, StringComparison.Ordinal);
            // `Expiration` نصٌّ («01 Aug 2026 00:00:00»): المقارنةُ الحرفيةُ تُقلِبُ السارِيَ منتهٍ.
            Assert.Contains("str_to_date(value,'%d %b %Y %H:%i:%s')", script, StringComparison.Ordinal);
            Assert.Contains("\"$valid\" -ge \"$valid_crit\"", script, StringComparison.Ordinal);
            Assert.Contains("\"$unknown_names\" -ge \"$name_crit\"", script, StringComparison.Ordinal);

            // المجموعُ لا يحكمُ إلا باستدعاءٍ صريحٍ من مشغّلٍ يقظٍ.
            Assert.Contains("--total-gate", script, StringComparison.Ordinal);
            var totals = script.Replace("\r\n", "\n").Split('\n')
                .Where(l => l.Contains("\"$rejects\" -ge")).ToList();
            Assert.True(totals.Count > 0,
                "لم يعُدِ المجموعُ مذكوراً في السُّلَّمِ — اختلَّ العقدُ الذي يُقرَأُ عليهِ هذا الحارسُ.");
            Assert.True(totals.All(l => l.Contains("total_gate")),
                "المجموعُ يحكمُ بغيرِ --total-gate: الفحصُ يوقظُ المشغّلَ كلَّ ساعةٍ على رقمٍ هو خطُّ " +
                "الأساسِ، فلا يبقى رصيدٌ للإنذارِ في الساعةِ التي يسقطُ فيها شيءٌ حقّاً.");

            // «لم نقرأْ» ليستْ «لا رفضَ»: خروجٌ 3 معَ إنذارٍ، لا صمتٌ أخضرُ.
            Assert.True(Regex.IsMatch(script, @"تعذّرَ قراءةُ[\s\S]{0,320}exit 3"),
                "سقوطُ القاعدةِ لم يعُدْ يُرىَ مفشولاً: فحصٌ يرجعُ ناجحاً حين لا يقرأُ يطمئنُ " +
                "المشغّلَ إلى الشيءِ الذي يجبُ أن يُقلِقَهُ.");
            // الإنذارُ يحملُ المستوىَ الذي قرّرَهُ السُّلَّمُ، لا «info» ثابتةً تُطفِئُ الفجواتِ.
            Assert.Contains("\"$HERE/notify-wa.sh\" \"$level\"", script, StringComparison.Ordinal);
        }

        [Fact]
        public void RejectProbeIsAnEyeAndCarriesNoSecretOnTheCommandLine()
        {
            var script = RepoFile("Scripts", "check-radius-rejects.sh");
            var writes = new[]
            {
                @"(?i)\bupdate\b", @"(?i)\binsert\b", @"(?i)\bdelete\b", @"(?i)\balter\b",
                @"(?i)\bdrop\b", @"(?i)\btruncate\b", @"^\s*rm\s", "docker run", "radclient", "systemctl"
            };
            var hits = writes.Where(p => Regex.IsMatch(script, p, RegexOptions.Multiline)).ToList();
            Assert.True(hits.Count == 0,
                "فحصُ الرفضِ لامستْ يَدُهُ شيئاً (" + string.Join("، ", hits) + "): هو عينٌ — قرارُ " +
                "الإغلاقِ في radius-down.md §٦ وقرارُ من يُبلَّغُ في notify-wa.sh، لا في سكربتِ العدِّ.");

            // كلمةُ المرورِ تُقرَأُ من بيئةِ الحاويةِ نفسِها. كلّ `$MYSQL_ROOT_PASSWORD` لا بدَّ أن
            // يسبقَهُ `\`: بلاهُ يتمدّدُ على المضيفِ — حيثُ لا قيمةَ لهُ — فيصيرُ الدخولُ بلا سرٍّ.
            Assert.Contains("MYSQL_ROOT_PASSWORD", script, StringComparison.Ordinal);
            Assert.Empty(Regex.Matches(script, @"(?<!\\)\$MYSQL_ROOT_PASSWORD"));
            Assert.DoesNotContain("mysql -p", script, StringComparison.Ordinal);

            // اسما القاعدةِ والحاويةِ يدخلانِ صدفَ الحاويةِ، فهما اليومَ حرفٌ ورقمٌ و_ و. و- فقط.
            Assert.Contains("*[!A-Za-z0-9_-]*", script, StringComparison.Ordinal);
            Assert.Contains("*[!A-Za-z0-9_.-]*", script, StringComparison.Ordinal);
        }

        [Fact]
        public void RejectProbeIsScheduledAndTheDeviationWrittenDown()
        {
            // التوثيقُ هنا جزءٌ من العقدِ: بوّابةٌ لا سطرَ cron لها عينٌ لا تراهَا، وانحرافٌ عن
            // نصِّ التكليفِ لا يُكتَبُ سببُهُ يتحوّلُ «خطأً» في أولِ مراجعةٍ بعدَ سنةٍ.
            var alerts = RepoFile("docs", "runbooks", "monitoring-alerts.md");
            var cron = Regex.Matches(alerts, @"(?m)^\d[^\n]*check-radius-rejects\.sh[^\n]*$").Cast<Match>().ToList();
            Assert.True(cron.Count == 1,
                "فحصُ الرافضينَ غيرُ مجدولٍ جدولةً واحدةً في §٣ — بلا cron لا إنذارَ، وبسطرينِ " +
                "يتضاربُ القياسُ معَ النافذةِ.");
            Assert.Contains("--window 60", cron[0].Value, StringComparison.Ordinal);
            Assert.True(Regex.IsMatch(alerts, @"\|\s*`check-radius-rejects\.sh`\s*\|"),
                "رموزُ خروجِ الفحصِ ليس لها صفٌّ في §٤: المشغّلُ يقرّرُ من الجدولِ لا من السجلِّ.");
            Assert.Contains("radpostauth_authdate_idx", alerts, StringComparison.Ordinal);

            var runbook = RepoFile("docs", "runbooks", "radius-down.md");
            Assert.Contains("Scripts/check-radius-rejects.sh", runbook, StringComparison.Ordinal);
            Assert.Contains("--total-gate", runbook, StringComparison.Ordinal);
            // الرقمُ الذي يشرحُ لماذا لا تُقسُ صنفَ «السارِيَ» على يومٍ كاملٍ.
            Assert.Contains("63,429", runbook, StringComparison.Ordinal);
        }

        private static string ServiceBlock(string compose, string serviceName)
        {
            var m = Regex.Match(compose, @"^  " + Regex.Escape(serviceName) + @":\r?\n(?<body>(?:[ ]{4,}.*\r?\n|\s*\r?\n)*)",
                RegexOptions.Multiline);
            Assert.True(m.Success, $"الخدمةُ «{serviceName}» غيرُ موجودةٍ في docker-compose.yml — الطبولوجيا تغيّرتْ.");
            return m.Groups["body"].Value;
        }

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
                directory = directory.Parent;
            Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
            return directory!.FullName;
        }
    }
}
