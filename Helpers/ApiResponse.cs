// backend/Helpers/ApiResponse.cs
namespace ISPSystem.Helpers
{
    public class ApiResponse<T>
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public T Data { get; set; } = default!;

        public static ApiResponse<T> Ok(T data, string message = "Success")
        {
            return new ApiResponse<T>
            {
                Success = true,
                Message = message,
                Data = data
            };
        }

        public static ApiResponse<string> Fail(string message)
        {
            return new ApiResponse<string>
            {
                Success = false,
                Message = message,
                Data = default!
            };
        }

        /// <summary>
        /// رفضٌ يحملُ ما يلزمُ الشاشةَ لتُكمل: كلمةُ السرِّ المرفوضةُ تقولُ «لا»، أمّا
        /// البابُ الذي يطلبُ جوابَ سؤالٍ قبلَ أن ينظرَ في الكلمةِ فيحتاجُ أن يردَّ
        /// بالسؤالِ مع الرفضِ، وإلا انتقلتِ الرحلةُ إلى منفذٍ آخرَ يسألُ عن الاسمِ
        /// علناً. لا شيءَ هنا يُسرُّ: الجوابُ لا يخرجُ أبداً.
        /// </summary>
        public static ApiResponse<T> Fail(string message, T data)
        {
            return new ApiResponse<T>
            {
                Success = false,
                Message = message,
                Data = data
            };
        }
    }
}