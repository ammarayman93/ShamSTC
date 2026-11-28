using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// فرع: مكانٌ إداري له مدير وهاتف وعنوان، لا جهاز توجيه.
    /// كان «الفرع» في النظام هو MikroTikDevice نفسه (عمود عليه التعليق
    /// «السيرفر/الراوتر المسؤول عن هذا العميل (فرع)») — ففرعٌ إداري بلا راوتر لا يمكن
    /// تسجيله، وفرعٌ يخدمه أكثر من جهاز لا يمكن أن يكون عموده واحداً، والتقارير
    /// الإدارية كانت تُفرَز بعناوين IP لا بأسماء أماكن.
    /// راوتر العميل يبقى حيث هو: هذه الطبقة فوقه، لا بديل عنه.
    /// </summary>
    public class Branch
    {
        public int Id { get; set; }

        /// <summary>رمز قصير فريد: DRM-01</summary>
        [MaxLength(30)]
        public string Code { get; set; }

        /// <summary>اسم الفرع: فرع دمشق الرئيسي</summary>
        [MaxLength(120)]
        public string Name { get; set; }

        /// <summary>المدينة — نفس خانة مدينة العميل، لتتجمّع الفروع تحتها</summary>
        [MaxLength(80)]
        public string City { get; set; }

        /// <summary>الحي/المنطقة داخل المدينة</summary>
        [MaxLength(80)]
        public string Area { get; set; }

        [MaxLength(200)]
        public string Address { get; set; }

        [MaxLength(30)]
        public string Phone { get; set; }

        /// <summary>مدير الفرع — اسمٌ حرّ؛ ربطه بكيان موظف قرارٌ منفصل</summary>
        [MaxLength(120)]
        public string Manager { get; set; }

        public bool IsActive { get; set; } = true;

        [MaxLength(300)]
        public string Notes { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        public ICollection<Client> Clients { get; set; }
        public ICollection<TowerSite> TowerSites { get; set; }
    }
}
