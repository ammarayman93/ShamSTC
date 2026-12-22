namespace ISPSystem.DTOs
{
    /// <summary>
    /// إتمامُ الدخولِ برمزٍ ثانٍ: الورقةُ التي خرجتْ من «/login» بعدَ كلمةِ السرِّ، والرمزُ
    /// من الجوالِ أو ورقةُ الاسترجاع. لا اسمَ مستخدمٍ هنا ولا كلمةَ سرّ — الورقةُ تقولُ
    /// أيُّ حسابٍ ينتظر، فلا يُفتَحُ بابُ تخمينِ اسمٍ على منفذٍ بلا جلسة.
    /// </summary>
    public class TwoFactorVerifyDto
    {
        public string Challenge { get; set; }
        public string Code { get; set; }
    }

    /// <summary>
    /// رمزٌ واحدٌ يُبرهنُ على أنَّ صاحبَ الجلسةِ يملكُ الجوالَ أو دفترَ الاسترجاع:
    /// يُستعملُ لتأكيدِ التفعيلِ وإلغائِه وتجديدِ الرموز. لا سرَّ في الطلبِ أبداً.
    /// </summary>
    public class TwoFactorCodeDto
    {
        public string Code { get; set; }
    }
}
