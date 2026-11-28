using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// نطاق عناوين (IPAM) — شبكة بCIDR مثل 10.10.0.0/22 تُدار مركزياً.
    /// PPPoE pools تُعرَّف هنا للتوثيق والمراقبة؛ العناوين الثابتة تُخصَّص فعلياً
    /// من StaticIpAssignments فلا يتكرر عنوان بين مشتركين أبداً.
    /// </summary>
    public class IpPool
    {
        public int Id { get; set; }

        /// <summary>اسم فريد: damascus-pppoe-01</summary>
        [MaxLength(100)]
        public string Name { get; set; }

        /// <summary>النطاق بصيغة CIDR: 10.10.0.0/22</summary>
        public string Subnet { get; set; }

        public string Gateway { get; set; }
        public string Dns1 { get; set; }
        public string Dns2 { get; set; }
        public int? VlanId { get; set; }

        /// <summary>PPPoE | Static | Management</summary>
        public string PoolType { get; set; } = "PPPoE";

        /// <summary>اختياري — نطاق مربوط ببرج معين</summary>
        public int? TowerSiteId { get; set; }
        public TowerSite TowerSite { get; set; }

        public string Notes { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<StaticIpAssignment> Assignments { get; set; }
    }

    /// <summary>
    /// خريطة عنوان IP ثابت — كل عنوان في النظام سطر واحد هنا.
    /// ClientId = null يعني العنوان حر أو محجوز يدوياً (Purpose).
    /// حذف العميل يحرّر العنوان تلقائياً (SetNull).
    /// </summary>
    public class StaticIpAssignment
    {
        public int Id { get; set; }

        public int IpPoolId { get; set; }
        public IpPool IpPool { get; set; }

        /// <summary>العنوان بصيغة dotted — فريد على مستوى النظام</summary>
        [MaxLength(45)]
        public string Address { get; set; }

        public int? ClientId { get; set; }
        public Client Client { get; set; }

        public string MacAddress { get; set; }

        /// <summary>غرض الحجز: مشترك، كاميرا، AP، محجوز للإدارة…</summary>
        public string Purpose { get; set; }

        public DateTime? AssignedAt { get; set; }
        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
