using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ISPSystem.Tests;

/// <summary>
/// عدّادُ الرّحلَاتِ إلى القاعدة. سببُ وجودِهِ أنَّ البطءَ لا يُصحَّحُ بالاستنتاج:
/// «أظنُّ أنَّ هذه الشاشةَ تقرأُ جدولَ المشتركين ثلاثَ مرّاتٍ» لا تُثبِتُ شيئاً، بينما
/// رقمٌ واحدٌ مأخوذٌ من المُعترِض نفسِهِ يُثبِتُها ويُثبِتُ زوالَها بعدَ الإصلاح.
///
/// العدُّ عندَ حدِّ القاعدةِ لا عندَ LINQ: ما يُجمَعُ في الذاكرةِ لا يُعَدُّ، وما يُرسَلُ
/// في رسالةٍ واحدةٍ بـ UNION أو Conditional Aggregate يُعَدُّ رحلةً واحدةً — وهو بالضبطُ
/// ما يريدهُ حارسُ السقف، لأنَّ كلفةَ الشاشةِ على MySQL عددُ الرّحلَاتِ لا عددُ تعبيراتِ C#.
/// </summary>
public sealed class QueryCounter : DbCommandInterceptor
{
    private readonly List<string> _reads = new();

    /// <summary>قراءاتٌ تُعيدُ صفوفًا (SELECT).</summary>
    public int Readers { get; private set; }

    /// <summary>قراءاتٌ تُعيدُ رقمًا (COUNT/SUM/...</summary>
    public int Scalars { get; private set; }

    /// <summary>كتاباتٌ (INSERT/UPDATE/DELETE) — تُعرَضُ ولا تُعَدُّ ضمنَ سقفِ القراءةِ.</summary>
    public int Writes { get; private set; }

    /// <summary>رحلةٌ كاملةٌ = سؤالٌ واحدٌ يصلُ إلى الخادمِ ويجيب.</summary>
    public int RoundTrips => Readers + Scalars;

    public IReadOnlyList<string> ReadStatements => _reads;

    /// <summary>علامةٌ زمنيّةٌ على العدّاد: الفرقُ بين علامتَينِ هو ما أكلَهُ طلبٌ واحد.</summary>
    public int Mark() => RoundTrips;

    public int Since(int mark) => RoundTrips - mark;

    /// <summary>سطرٌ للقراءةِ المطبعيّةِ عندَ إخفاقِ الحارس: أينَ ذهبتِ الرّحلَاتُ الزائدة.</summary>
    public string DescribeReads()
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < _reads.Count; i++)
        {
            var one = _reads[i].Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal);
            one = one.Replace("\t", " ", StringComparison.Ordinal).Trim();
            if (one.Length > 110) one = one[..110] + "…";
            sb.Append('[').Append(i + 1).Append("] ").Append(one).Append(Environment.NewLine);
        }
        return sb.ToString();
    }

    private void Note(DbCommand command, bool reader)
    {
        if (reader)
        {
            Readers++;
            _reads.Add(command.CommandText ?? "");
        }
        else
        {
            Scalars++;
            _reads.Add(command.CommandText ?? "");
        }
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Note(command, true);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Note(command, true);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command,
        CommandEventData eventData, InterceptionResult<object> result)
    {
        Note(command, false);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        Note(command, false);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result)
    {
        Writes++;
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Writes++;
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }
}
