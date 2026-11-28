using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// سجلّ دمج عميل مكرّر في عميل باقٍ. الدمج ينقل الصفوف من اسم إلى اسم، فبلا هذا
    /// السجل لا يعرف أحدٌ بعد شهرٍ أيَّ جدولٍ لُمس وأيَّ صفّ كان للمغادر — ولا طريق للرجوع.
    /// الصفوف المنقولة تُذكر جدولاً جدولاً بالاسم والمعرّف لا بالعدد، لأن التراجع يجب
    /// أن يمسّ ما مسّه الدمج فقط.
    /// </summary>
    public class ClientMerge
    {
        public int Id { get; set; }

        public int WinnerClientId { get; set; }
        public int LoserClientId { get; set; }

        // لقطة الاسم وقت القرار: العميلان قد يُحذفان نهائياً لاحقاً، والسجل يبقى مقروءاً.
        public string WinnerUsername { get; set; }
        public string LoserUsername { get; set; }

        /// <summary>حالة المغادر قبل الدمج — التراجع يعيدها، وإلا عاد كل مدموج «Active».</summary>
        public string LoserStatus { get; set; }

        public int RowsMoved { get; set; }

        /// <summary>هل تخطّى المدير حاجز RADIUS/الاشتراك المتعمّد بقرار صريح.</summary>
        public bool Forced { get; set; }
        public string ForceReason { get; set; }

        /// <summary>اسم الموظف المنفّذ (نصٌّ لا مفتاح أجنبي: السجل يبقى بعد حذف المستخدم).</summary>
        public string PerformedBy { get; set; }

        /// <summary>Applied | Undone</summary>
        public string Status { get; set; } = "Applied";

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UndoneAt { get; set; }
        public string UndoneBy { get; set; }

        public ICollection<ClientMergeItem> Items { get; set; }
    }

    /// <summary>صفٌّ واحد نقله الدمج، باسم الجدول ومعرّفه — خريطة التراجع.</summary>
    public class ClientMergeItem
    {
        public int Id { get; set; }

        public int MergeId { get; set; }

        /// <summary>اسم الجدول كما في القاعدة (Subscriptions، Invoices، …).</summary>
        public string TableName { get; set; }

        public int RowId { get; set; }
    }
}
