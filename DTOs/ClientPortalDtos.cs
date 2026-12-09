namespace ISPSystem.DTOs
{
    /// <summary>
    /// تغيير العميل كلمة مروره من بوابته. الكلمة نفسها تفتح البوابة وتفتح جلسة
    /// الإنترنت (اسم المستخدم هو حساب RADIUS نفسه)، فلا يكفي تحقّق طرف واحد.
    /// التحقق يدوي في النقطة: قواعد الاسم هنا أرقام وحروف، ورسائل ModelState
    /// الافتراضية إنكليزية وتخرج خارج غلاف ApiResponse الذي تفهمه الواجهة.
    /// </summary>
    public class ChangeClientPasswordDto
    {
        public string CurrentPassword { get; set; }
        public string NewPassword { get; set; }
        public string ConfirmPassword { get; set; }
    }

    /// <summary>
    /// طلب إصدار رابط تفعيل لموظف. المدّة بالساعات لأن العقد الذي يوقّعه الموزّع
    /// قد يكون اليومَ نفسه أو بعد أسبوع، ومن يتحكّم بالمدّة هو من يرسل الرابط.
    /// </summary>
    public class ActivationLinkDto
    {
        public int Hours { get; set; }
        public string Notes { get; set; }
    }

    /// <summary>
    /// سؤالُ الرابط قبل استهلاكه. التوكنُ في الجسم لا في العنوان: مسارُ الطلبِ يُسجَّل
    /// في سجلّ الوصول عند كل طبقةٍ بين الزبون والسيرفر، ورابطُ التفعيل سِرٌّ مرةً واحدة.
    /// </summary>
    public class ActivationCheckDto
    {
        public string Token { get; set; }
    }

    /// <summary>
    /// استهلاك رابط التفعيل من بوابة العميل: التوكن هو الدليل، فلا حاجة إلى اسم
    /// مستخدم أو كلمة مرور قديمة — ومن سرق الرابط وحده يستطيع أن يضع مكانه كلمة.
    /// </summary>
    public class ActivateAccountDto
    {
        public string Token { get; set; }
        public string Password { get; set; }
        public string ConfirmPassword { get; set; }
    }
}
