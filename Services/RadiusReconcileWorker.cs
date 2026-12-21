using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// حلقةُ المُصالحةِ الدوريةِ بين اللوحةِ وRADIUS (#255 — البندُ 2.7).
    ///
    /// البابُ الأولُ Enabled يقرّرُ هل تُقرَأُ الدورةُ أصلاً؛ والثاني AutoRepair يقرّرُ هل
    /// تمدُّ اليدُ وتكتبُ أو تقفُ عندَ الجردِ. كلاهما مطفأٌ افتراضياً لأنَّ الكتابةَ هنا
    /// Auth-Type Reject على ناسٍ حقيقيّين: أولُ دورةٍ على الإنتاجِ جردٌ يُقرَأُ لا إصلاحٌ يُنفَّذُ.
    ///
    /// لماذا حلقةٌ لا نداءٌ داخلَ الطلبِ الوظيفيِّ؟ لأنَّ الانحرافَ لا يقعُ لحظةَ الضغطِ على
    /// زرٍّ، بل حين يفشلُ سطرٌ في radcheck ولا يعودُ أحدٌ خلفَ التحذيرِ الذي رجعهُ كاتبُ
    /// الشبكةِ الواحدُ. الدوريةُ هي ما يُحوّلُ التحذيرَ المنسيَّ إلى حالةٍ مقروءةٍ ثم مصلَحةٍ.
    ///
    /// السقفُ في الدورةِ الواحدةِ (MaxRepairs) يبقى حاكماً حتى مع اليدينِ مفتوحتينِ، فلا
    /// تُغلِقُ قاعدةُ رديئةُ القراءةِ كلَ بطاقاتِ الشركةِ في ستّينَ دقيقةٍ.
    /// </summary>
    public class RadiusReconcileWorker : BackgroundService
    {
        /// <summary>إقلاعٌ بعدَ الترقيةِ والاستقبالِ: لا كتابةَ في radcheck قبلَ أن تُقرَأَ البيئةُ.</summary>
        private static readonly TimeSpan FirstRunDelay = TimeSpan.FromSeconds(45);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<RadiusReconcileWorker> _logger;
        private readonly bool _enabled;
        private readonly bool _autoRepair;

        public RadiusReconcileWorker(
            IServiceScopeFactory scopeFactory,
            Microsoft.Extensions.Configuration.IConfiguration configuration,
            ILogger<RadiusReconcileWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _enabled = configuration.GetValue("Radius:Reconcile:Enabled", false);
            _autoRepair = configuration.GetValue("Radius:Reconcile:AutoRepair", false);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled)
            {
                _logger.LogWarning(
                    "مُصالحةُ RADIUS مطفأةٌ (Radius:Reconcile:Enabled=false) — الفارقُ بين اللوحةِ وradcheck لا يُجرَدُ ولا يُصلَحُ");
                return;
            }

            _logger.LogInformation(
                "مُصالحةُ RADIUS بدأتْ: يدُ الإصلاحِ {Mode}؛ الجردُ يُعادُ كلَّ دورةٍ مهما كانتِ اليدُ.",
                _autoRepair ? "مفتوحةٌ خلفَ سقفِ الدورةِ" : "مغلقةٌ (جردٌ فقط)");

            try
            {
                await Task.Delay(FirstRunDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                var minutes = RadiusReconcilePolicy.DefaultIntervalMinutes;
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var svc = scope.ServiceProvider.GetRequiredService<RadiusReconcileService>();
                    minutes = svc.IntervalMinutes;
                    var r = await svc.ReconcileAsync(_autoRepair, 25, stoppingToken);

                    if (!r.Reachable)
                        _logger.LogWarning("مُصالحةُ RADIUS: {Note}", r.Note);
                    else if (r.Critical > 0 || r.Repaired > 0 || r.Failed > 0)
                        _logger.LogInformation(
                            "مُصالحةُ RADIUS: {Cards} بطاقةً | {Critical} حرجاً | {NeedsRepair} تنتظرُ يداً | {Repaired} أُصلِحَ | {Failed} تعذّرَ | {Deferred} أُجِّلَ | {Orphans} هويةً بلا بطاقةٍ — {Note}",
                            r.Cards, r.Critical, r.NeedsRepair, r.Repaired, r.Failed, r.Deferred, r.OrphanTotal, r.Note);
                    else
                        _logger.LogInformation(
                            "مُصالحةُ RADIUS: {Cards} بطاقةً لا حرجَ فيها، و{Orphans} هويةً بلا بطاقةٍ.",
                            r.Cards, r.OrphanTotal);
                }
                catch (Exception ex)
                {
                    // دورةٌ سقطتْ أخفُّ من حاويةٍ تسقطُ بمسحٍ خلفيٍّ: لا شيءَ في المُصالحةِ
                    // يضيعُ بانتهاءِ الدورةِ، لأنَّ الانحرافَ باقٍ في القاعدةِ يُقرَأُ الدورةَ القادمةَ.
                    _logger.LogError(ex, "فشلتْ دورةُ مُصالحةِ RADIUS");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(minutes), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
