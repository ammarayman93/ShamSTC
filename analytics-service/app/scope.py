"""نطاقُ المراكز كما تصل من طبقةِ .NET.

القاعدةُ التي يجب ألّا تُفهم خطأً: هذه الخدمةُ ليست صاحبَ القرار. البوابةُ الوحيدة
التي تعرف من المتصلُ وما يملك هي ASP.NET (BranchScopeService)، وهي ترسل النتيجة
هنا مع كل طلب. لذلك يُطبَّق النطاقُ مرتين بحزمٍ واحد: مرةً في .NET على الطلبِ
الوارد من المتصفّح، ومرةً هنا على النصِّ SQL — فلو صار لهذه الخدمة منفذٌ مفتوحٌ
يوماً، فإن رقمَ مركزٍ لا يُمرَّر إليها لن يفتح بياناتِ مركزٍ آخر.

دلالاتُ الأرقام مطابقةٌ لـ BranchScope:
  unrestricted=true            → لا شرطَ على الفرع إطلاقاً (المالك/multi_center.all)
  unrestricted=false + أرقام    → العملاءُ المسندون إلى هذه المراكز فقط
  unrestricted=false + فارغة    → موظّفٌ مُقيَّدٌ بلا مركز: لا يرى شيئاً، ولا يُفسَّر
                                  الفراغُ «كلَّ المراكز الفارغة»
الصفُّ الذي لا بطاقةَ له (ClientId=0 في جدول الاستهلاك) ملكُ الإدارة وحدها، لأن
صاحبَ البطاقة المحذوفة لم يعد له مركزٌ يُنسب إليه.
"""
from __future__ import annotations

from dataclasses import dataclass


@dataclass(frozen=True)
class Scope:
    unrestricted: bool
    branch_ids: tuple[int, ...]

    @staticmethod
    def parse(unrestricted: bool, branch_ids: str | None) -> "Scope":
        ids: list[int] = []
        for part in (branch_ids or "").replace(";", ",").split(","):
            part = part.strip()
            if not part:
                continue
            if not part.lstrip("-").isdigit():
                raise ValueError(f"معرّفُ مركزٍ غيرُ رقمي: «{part}»")
            ids.append(int(part))
        return Scope(unrestricted=bool(unrestricted), branch_ids=tuple(dict.fromkeys(ids)))

    @property
    def empty(self) -> bool:
        return not self.unrestricted and not self.branch_ids

    def where(self, client_id_col: str, alias: str = "c") -> tuple[str, list[object]]:
        """قطعةُ WHERE تربط عمودَ العميل في جدولِ الاستهلاك ببطاقتِه."""
        if self.unrestricted:
            return "1=1", []
        if self.empty:
            return "1=0", []
        marks = ",".join(["%s"] * len(self.branch_ids))
        sql = (f"EXISTS (SELECT 1 FROM Clients {alias} "
               f"WHERE {alias}.Id = {client_id_col} AND {alias}.BranchId IN ({marks}))")
        return sql, list(self.branch_ids)

    def describe(self) -> str:
        if self.unrestricted:
            return "كل المراكز"
        if self.empty:
            return "بلا مركز مُسند"
        return "مراكز: " + ",".join(str(b) for b in self.branch_ids)
