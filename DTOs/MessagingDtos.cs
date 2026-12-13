namespace ISPSystem.DTOs
{
    /// <summary>
    /// صفٌّ في جدول الرسائل الخارجة كما تراه شاشة الموظف. النصّ محفوظٌ لا مُولَّد،
    /// فما يقرأه الموظّف هو ما كان يجب أن يصل للمشترك حرفياً.
    /// </summary>
    public class OutboxMessageDto
    {
        public int Id { get; set; }
        public string Kind { get; set; }
        public string KindLabel { get; set; }
        public int? ClientId { get; set; }
        public int? SubscriptionId { get; set; }
        public string ClientName { get; set; }
        public string Phone { get; set; }
        public string PhoneE164 { get; set; }
        public string Body { get; set; }

        /// <summary>رابط واتساب مبنيٌّ من المحفوظ لحظة القراءة — لا يُخزَّن لأنه اشتقاق.</summary>
        public string WhatsappLink { get; set; }

        public string Provider { get; set; }
        public string Status { get; set; }
        public string StatusLabel { get; set; }
        public int Attempts { get; set; }
        public string Error { get; set; }
        public string CreatedBy { get; set; }
        public string DedupeKey { get; set; }
        public System.DateTime CreatedAt { get; set; }
        public System.DateTime? SentAt { get; set; }
    }

    public class MessagingListDto
    {
        public System.Collections.Generic.List<OutboxMessageDto> Items { get; set; } = new();
        public int Total { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
        public System.Collections.Generic.Dictionary<string, int> StatusCounts { get; set; } = new();
        public System.Collections.Generic.Dictionary<string, int> KindCounts { get; set; } = new();

        /// <summary>ماذا يقول الكتالوج الآن — لتعرف الشاشةُ لماذا لا يظهر جديد.</summary>
        public MessagingStateDto State { get; set; }
    }

    /// <summary>حالة القناة كما تُقرأ من الإعدادات والبيئة، بلا أسرار طبعا.</summary>
    public class MessagingStateDto
    {
        public bool Enabled { get; set; }
        public bool Welcome { get; set; }
        public bool Expiry { get; set; }
        public bool Activation { get; set; }
        public bool Expired { get; set; }
        public bool Renewal { get; set; }
        public bool Invoice { get; set; }
        public string Provider { get; set; }
        public int ExpiryDays { get; set; }
        public bool HttpConfigured { get; set; }
        public string Note { get; set; }
    }

    /// <summary>نصٌّ مُركَّب لم يُحفظ: للعاينة قبل الإرسال ولرابط الترحيب في ردّ الإنشاء.</summary>
    public class MessagePreviewDto
    {
        public string Kind { get; set; }
        public string KindLabel { get; set; }
        public string ClientName { get; set; }
        public string Phone { get; set; }
        public string PhoneE164 { get; set; }
        public string Body { get; set; }

        /// <summary>يُبنى من النصّ لا من المحفوظ: العاينةُ لا تدّعي أنها سطرٌ في الجدول.</summary>
        public string WhatsappLink { get; set; }

        /// <summary>البصمة التي كان سيُكتب بها السطر — «هلكرر هذه الرسالة من قبل؟».</summary>
        public string DedupeKey { get; set; }

        /// <summary>لماذا تُكتب أو لا تُكتب — يقولته الشاشة بدل أن تُخمّن حالة الإعدادات.</summary>
        public string Reason { get; set; }
    }

    /// <summary>إقرارُ موظفٍ بأن الرسالة خرجت، وسببُه إن كتب واحداً.</summary>
    public class MarkMessageSentDto
    {
        public string Note { get; set; }
    }
}
