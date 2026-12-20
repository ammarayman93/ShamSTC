/**
 * ثمانيُ شاشاتٍ تسألُ الخادمَ كلَّ خمسَ عشرةَ إلى ستّينَ ثانية، وهي تعملُ في
 * الصفحةِ الخلفيةِ كما تعملُ أمامَ الناظر: مُعلِّمٌ تركَ اللوحةَ في تبويبٍ مطويٍّ
 * يدفعُ كلَّ قراءةٍ ثقيلةٍ (مدققةٍ كانت أو مسحاً لجدولِ الجلساتِ) وهو لا يقرأُها.
 * النبضُ هنا لا يُوقَفُ بل يُجَّلُ: لا رحلةَ والتبويبُ مخفيّ، وأولُ ما يظهرُ
 * الناظرُ تُسألُ الشاشةُ من فورِها فلا تجدهُ عندَ رجعتِهِ رقماً من قبلِ دقائق.
 */
export function startIdlePoll(run: () => void, everyMs: number): () => void {
    let stopped = false;

    const tick = () => {
        if (document.hidden) return;
        run();
    };

    const onVisibility = () => {
        if (stopped || document.hidden) return;
        run();
    };

    const timer = window.setInterval(tick, everyMs);
    document.addEventListener('visibilitychange', onVisibility);

    return () => {
        stopped = true;
        window.clearInterval(timer);
        document.removeEventListener('visibilitychange', onVisibility);
    };
}
