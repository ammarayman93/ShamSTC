namespace ISPSystem.DTOs
{
    /// <summary>
    /// السرعةُ تُختارُ باقةً لا رقماً: القلمُ الحرُّ كانَ يكتبُ سقفاً في radreply لا تعرفُ
    /// البطاقةُ باقتَهُ، فيأخذُ كلُّ تحصيلٍ أو تجديدٍ لاحقٍ سرعةَ الباقةِ القديمةِ ويكتبُها
    /// فوقَ يدِ المُشغِّلِ.
    /// </summary>
    public class UpdateSpeedDto
    {
        public int? PlanId { get; set; }
    }
}
