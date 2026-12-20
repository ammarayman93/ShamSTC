using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// كاتبُ حالةِ الوصلة. الوصلةُ لا تُطرَقُ علبةً ثالثةً على الهواء: تُشتَقُّ كلُّ أعمدةِ
    /// مراقبتِها من بطاقتي طرفَيها، فلا سؤالَ زيادةً في الجولةِ ولا رقمٌ من مصدرٍ ثالثٍ
    /// يُخالِفُ ما تراه البطاقة. ولا تُلمَسُ الوصلةُ إلا إذا كانَ لأحدِ طرفَيها خبرٌ
    /// داخلَ النافذة: لا قراءةَ فلا حكم، والعمودُ الفارغُ جوابُ «لم تُجِب» لا «صفر».
    /// </summary>
    public static class RadioLinkSync
    {
        /// <summary>
        /// نافذةُ الجواب: أطولُ من دورةِ جامعٍين حتى لا تُصرَفَ الوصلةُ عن حالِها لأنَّ
        /// علبةً سُئِلت قبلَ سبعِ دقائق، وأقصرُ من ساعةٍ حتى لا يطمئنَّ مشغّلٌ على وصلةٍ صامتة.
        /// </summary>
        internal static readonly TimeSpan FreshWindow = TimeSpan.FromMinutes(30);

        /// <summary>خمسٌ وسبعون ديسيبلًا: نفسُ عتبةِ قاعدةِ الإنذارِ البذر، فلا تقولُ الشاشةُ «متاحة» لما يقولُ الجرسُ «ضعيفة».</summary>
        internal const double WeakSignalDbm = -75;

        /// <summary>نفسُ سقفِ لوحةِ المرور: فوقَهُ الوصلةُ ممتلئةٌ لا «جيّدةٌ برقمٍ كبير».</summary>
        internal const double SaturatedPercent = NetworkTrafficService.SaturatedPercent;

        internal sealed class LinkState
        {
            public string Status { get; set; }
            public DateTime? LastSeenAt { get; set; }
            public double? TxMbps { get; set; }
            public double? RxMbps { get; set; }
            public double? UtilizationPercent { get; set; }
            public double? SignalDbm { get; set; }
            public DateTime? LastUpAt { get; set; }
            public DateTime? LastDownAt { get; set; }
            public long? ErrorSeconds { get; set; }
        }

        /// <summary>
        /// الحكمُ خالصٌ بلا قاعدةٍ ولا سياق: ساقطٌ واحدٌ يُسقِطُ الوصلةَ كلَّها، وصمتُ طرفٍ
        /// مع حياةِ الآخرِ جوابٌ «مُعتلّة» لا «متاحة» — فلا تُرفَعُ شهادةُ وصولٍ على نصفِ الطريق.
        /// الطرفانِ معاً خارجَ النافذةِ فراغٌ: لا كتابةَ على ما لم يُسأل.
        /// </summary>
        /// <param name="asked">
        /// من طُرِقَ في هذه الجولةِ فعلياً: سكتَت العلبةُ الآن خبرٌ حاضرٌ وإن بقِيَ ختمُ
        /// آخرِ جوابٍ لها قديماً، لأنَّ البطاقةَ لا تُحدِّثُ «آخرَ نجحت» عند الفشل.
        /// </param>
        internal static LinkState Derive(PtpLink link, RadioDevice from, RadioDevice to, DateTime now,
            ICollection<int> asked = null)
        {
            if (link == null) return null;
            var sides = new[] { from, to }.Where(d => d != null).ToList();
            if (sides.Count == 0) return null;
            if (!sides.Any(d => Fresh(d, now, asked))) return null;

            var up = sides.Count(d => IsUp(d, now, asked));
            var down = sides.Any(d => IsDown(d, now, asked));

            // الحمولَةُ من جهةِ الإرسالِ المسمّاةِ في السجلّ: ما يُرسِلُهُ الطرفُ الأولُ هو
            // صاعدُ الوصلة، وإن سَكَتَ يُقرأُ من مرآةِ الطرفِ الآخر قبلَ أن يُترَكَ فراغاً.
            var tx = from?.TxMbps ?? to?.RxMbps;
            var rx = from?.RxMbps ?? to?.TxMbps;
            var util = NetworkTrafficService.UtilOf(tx, rx, link.CapacityMbps);
            var seen = sides.Where(d => d.LastSeenAt != null).Select(d => d.LastSeenAt.Value).ToList();
            var signals = new[] { from?.SignalDbm, to?.SignalDbm }.Where(v => v != null).Select(v => v.Value).ToList();

            var status = down ? "Offline" : up == sides.Count ? "Online" : "Degraded";
            if (status == "Online" && ((signals.Count > 0 && signals.Min() <= WeakSignalDbm)
                || (util != null && util.Value >= SaturatedPercent)))
                status = "Degraded";

            // الانتقالاتُ تُحفَظُ لا تُستَنتَج: الوصلةُ التي كانت «مُعتلّة» ثم صارت «متاحة»
            // لم تُقلَعْ من انقطاع، ومن ادّعى ذلك أخطأَ في حسابِ مدةِ التوفّر. حدُّ السقوطِ
            // هو السقوطُ نفسُه، فإشغالٌ كاملٌ أو إشارةٌ ضعيفةٌ لا تفتحُ انقطاعاً ولا تُغلقُه.
            var wasDown = IsDead(link.Status);
            var isDown = IsDead(status);

            // ثوانيُ الانقطاعِ تُغلَقُ عندَ الصعودِ لا في أثناءِ السقوط: انقطاعٌ لم ينتهِ
            // بعدُ ليس ماضياً يُجمَع، ومن جمعَهُ ثم جمعَهُ ثانيةً بعدَ إعادةِ تشغيلٍ عدَّ
            // ساعةً واحدةً انقطاعَين. والعدّادُ تراكميٌّ فيُزادُ ولا يُستبدَل، وساقطٌ بلا
            // ختمِ سقوطٍ في السجلّ لا يُخترَعُ لهُ مدى.
            var errorSeconds = link.ErrorSeconds;
            if (!isDown && wasDown && link.LastDownAt != null && now > link.LastDownAt.Value)
                errorSeconds = (errorSeconds ?? 0L) + (long)(now - link.LastDownAt.Value).TotalSeconds;

            return new LinkState
            {
                Status = status,
                LastSeenAt = seen.Count > 0 ? seen.Min() : (DateTime?)null,
                TxMbps = tx,
                RxMbps = rx,
                UtilizationPercent = util,
                SignalDbm = signals.Count > 0 ? signals.Min() : (double?)null,
                LastUpAt = !isDown && wasDown ? now : link.LastUpAt,
                LastDownAt = isDown && !wasDown ? now : link.LastDownAt,
                ErrorSeconds = errorSeconds
            };
        }

        /// <summary>
        /// يُرجَعُ «كُتِبَ شيءٌ» ليُجمَلَ الحفظُ بعدَ الوصلةِ الأخيرة. «آخرُ عُدِّلَ» لا يُمَسّ:
        /// هو ختمُ تعديلِ السجلّ لا ختمُ آخرِ قراءة، والخلطُ بينهما يُضيّعُ على المشغّلِ مَن
        /// غيّرَ الوصلةَ ومتى.
        /// </summary>
        internal static bool Apply(PtpLink link, RadioDevice from, RadioDevice to, DateTime now,
            ICollection<int> asked = null)
        {
            var state = Derive(link, from, to, now, asked);
            if (state == null) return false;

            var changed = !string.Equals(link.Status, state.Status, StringComparison.OrdinalIgnoreCase)
                || link.LastSeenAt != state.LastSeenAt
                || link.TxMbps != state.TxMbps
                || link.RxMbps != state.RxMbps
                || link.UtilizationPercent != state.UtilizationPercent
                || link.SignalDbm != state.SignalDbm
                || link.LastUpAt != state.LastUpAt
                || link.LastDownAt != state.LastDownAt
                || link.ErrorSeconds != state.ErrorSeconds;

            if (!changed) return false;

            link.Status = state.Status;
            link.LastSeenAt = state.LastSeenAt;
            link.TxMbps = state.TxMbps;
            link.RxMbps = state.RxMbps;
            link.UtilizationPercent = state.UtilizationPercent;
            link.SignalDbm = state.SignalDbm;
            link.LastUpAt = state.LastUpAt;
            link.LastDownAt = state.LastDownAt;
            link.ErrorSeconds = state.ErrorSeconds;
            return true;
        }

        /// <summary>
        /// وصلاتُ ما طُرِقَ من البطاقاتِ بعدَ كلِّ جولةِ قراءة. لا بوابةَ جردٍ هنا لأنَّ شيئاً
        /// من الملكيةِ ولا من العناوينِ لا يُمَسّ، فلا تزاحمَ مع الاكتشافِ على أعمدةٍ يملكها
        /// هذا الكاتبُ وحدَه.
        /// </summary>
        public static async Task<int> ForDevicesAsync(AppDbContext db, IEnumerable<int> deviceIds,
            CancellationToken ct = default)
        {
            var asked = new HashSet<int>(deviceIds ?? Enumerable.Empty<int>());
            if (asked.Count == 0) return 0;

            var ids = asked.ToList();
            var links = await db.PtpLinks
                .Where(l => l.FromDeviceId != null && ids.Contains(l.FromDeviceId.Value)
                    || l.ToDeviceId != null && ids.Contains(l.ToDeviceId.Value))
                .ToListAsync(ct);
            return links.Count == 0 ? 0 : await WriteAsync(db, links, asked, ct);
        }

        private static async Task<int> WriteAsync(AppDbContext db, List<PtpLink> links,
            ICollection<int> asked, CancellationToken ct)
        {
            var ids = links
                .SelectMany(l => new[] { l.FromDeviceId, l.ToDeviceId })
                .Where(i => i != null)
                .Select(i => i.Value)
                .Distinct()
                .ToList();
            if (ids.Count == 0) return 0;

            var cards = await db.RadioDevices.Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
            var now = DateTime.Now;
            var written = 0;

            foreach (var link in links)
            {
                if (Apply(link, CardOf(cards, link.FromDeviceId), CardOf(cards, link.ToDeviceId), now, asked))
                    written++;
            }

            if (written > 0) await db.SaveChangesAsync(ct);
            return written;
        }

        private static RadioDevice CardOf(Dictionary<int, RadioDevice> cards, int? id)
            => id != null && cards.TryGetValue(id.Value, out var c) ? c : null;

        private static bool Fresh(RadioDevice d, DateTime now, ICollection<int> asked)
            => (asked != null && asked.Contains(d.Id))
            || (d.LastSeenAt != null && now - d.LastSeenAt.Value <= FreshWindow);

        private static bool IsUp(RadioDevice d, DateTime now, ICollection<int> asked)
            => Fresh(d, now, asked) && IsOnline(d.Status);

        private static bool IsDown(RadioDevice d, DateTime now, ICollection<int> asked)
            => Fresh(d, now, asked) && IsDead(d.Status);

        private static bool IsOnline(string status)
            => string.Equals((status ?? "").Trim(), "Online", StringComparison.OrdinalIgnoreCase);

        private static bool IsDead(string status)
        {
            var s = (status ?? "").Trim();
            return s.Equals("Unreachable", StringComparison.OrdinalIgnoreCase)
                || s.Equals("Offline", StringComparison.OrdinalIgnoreCase)
                || s.Equals("Down", StringComparison.OrdinalIgnoreCase);
        }
    }
}
