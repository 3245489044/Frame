using System;
using System.Collections.Generic;
using System.Text;

namespace Modules.Governance.State;

/// <summary>
/// 状态作用域层级（8 层，Process → Step）：状态身份的第一维，**不是值**。
/// <para>与 <c>LimitScopeKind</c>（只服务限额的 6 层）正交：本枚举是状态面的完整坐标，供任何状态类共用；
/// 限额域需要时自行向下映射，不得反向让状态面裁剪层级。</para>
/// <para>枚举序 = 路径深度（子层必须是父层 + 1），不得随意调整。</para>
/// </summary>
public enum StateScopeKind
{
    /// <summary>进程（路径根；跨进程唯一性由该段 id 承担）。</summary>
    Process = 0,

    /// <summary>会话。</summary>
    Session = 1,

    /// <summary>任务。</summary>
    Task = 2,

    /// <summary>运行（一次 run 实例）。</summary>
    Run = 3,

    /// <summary>轮。</summary>
    Round = 4,

    /// <summary>轮内回合。</summary>
    Turn = 5,

    /// <summary>一次调用（工具 / LLM）。</summary>
    Call = 6,

    /// <summary>调用内步骤。</summary>
    Step = 7,
}

/// <summary>路径中的一段：层级 + 该层实体标识。</summary>
/// <param name="Kind">层级。</param>
/// <param name="Id">该层实体标识（非空、不得含 <c>:</c> 或 <c>/</c>）。</param>
public readonly record struct StateScopeSegment(StateScopeKind Kind, string Id)
{
    /// <summary>形态校验（不合格 ⇒ 抛；路径构造与解析共用同一判据）。</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "作用域层级未在受控词内。");
        }

        ValidateId(Id, nameof(Id));
    }

    internal static void ValidateId(string? id, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("作用域段的实体标识不可为空。", parameterName);
        }

        if (id.Contains(':') || id.Contains('/'))
        {
            throw new ArgumentException(
                "作用域段的实体标识不得包含 ':' 或 '/'（会破坏路径规范形）。", parameterName);
        }
    }
}

/// <summary>
/// 状态作用域路径：从某一层起、逐层 + 1 的**连续前缀**（可止于任意层）。
/// <para>规范形：<c>process:p1/session:s1/task:t1/run:r1</c>；等值判据 = 规范形逐字相等。</para>
/// <para>纪律：① 只允许「开始即定根 + 逐层追加」，不允许跳层 / 倒序 / 重复；
/// ② 身份先于值（无 ScopePath 的状态不允许存在）；③ 路径是**不可变值**，追加返回新实例。</para>
/// <para>允许从非 Process 层开始（如只知会话的子场景），但同一状态的所有 facet 必须使用**同一路径实例来源**，
/// 否则同一实体退化为多条身份（第二真源）。</para>
/// </summary>
public sealed class StateScopePath : IEquatable<StateScopePath>
{
    private readonly StateScopeSegment[] _segments;
    private readonly string _canonical;

    private StateScopePath(StateScopeSegment[] segments)
    {
        _segments = segments;

        var text = new StringBuilder(32);
        for (var index = 0; index < segments.Length; index++)
        {
            if (index > 0) text.Append('/');
            text.Append(KindToken(segments[index].Kind)).Append(':').Append(segments[index].Id);
        }

        _canonical = text.ToString();
    }

    /// <summary>路径根为进程（唯一可完整表达跨进程身份的形式）。</summary>
    public bool IsRootedAtProcess => _segments[0].Kind == StateScopeKind.Process;

    /// <summary>路径深度（段数，≥ 1）。</summary>
    public int Depth => _segments.Length;

    /// <summary>叶层。</summary>
    public StateScopeKind LeafKind => _segments[^1].Kind;

    /// <summary>叶层实体标识。</summary>
    public string LeafId => _segments[^1].Id;

    /// <summary>全部段（根 → 叶，只读）。</summary>
    public IReadOnlyList<StateScopeSegment> Segments => _segments;

    /// <summary>父路径（根路径 ⇒ null）。</summary>
    public StateScopePath? Parent
        => _segments.Length <= 1 ? null : new StateScopePath(_segments[..^1]);

    /// <summary>规范形（诊断 / 持久化游标用；禁参与业务判定以外的拼装）。</summary>
    public override string ToString() => _canonical;

    /// <summary>构造单段路径（开始即定根）。</summary>
    public static StateScopePath Start(StateScopeKind kind, string id)
    {
        var segment = new StateScopeSegment(kind, id);
        segment.Validate();
        return new StateScopePath(new[] { segment });
    }

    /// <summary>构造进程根路径（最常用入口）。</summary>
    public static StateScopePath Root(string processId) => Start(StateScopeKind.Process, processId);

    /// <summary>
    /// 追加下一层段（必须恰为叶层 + 1；否则抛）。
    /// <para>返回新实例，不修改本实例。</para>
    /// </summary>
    public StateScopePath Add(StateScopeKind kind, string id)
    {
        var expected = (StateScopeKind)((int)_segments[^1].Kind + 1);
        if (kind != expected)
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind), kind, $"作用域路径只能逐层追加：期望 {expected}，实际 {kind}。");
        }

        var segment = new StateScopeSegment(kind, id);
        segment.Validate();

        var next = new StateScopeSegment[_segments.Length + 1];
        Array.Copy(_segments, next, _segments.Length);
        next[^1] = segment;
        return new StateScopePath(next);
    }

    /// <summary>宽松追加（层级不连续 ⇒ false，不抛）。</summary>
    public bool TryAdd(StateScopeKind kind, string id, out StateScopePath path)
    {
        path = this;
        if (kind != (StateScopeKind)((int)_segments[^1].Kind + 1)) return false;
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (id.Contains(':') || id.Contains('/')) return false;

        path = Add(kind, id);
        return true;
    }

    /// <summary>取指定层的实体标识（未出现 ⇒ false）。</summary>
    public bool TryGet(StateScopeKind kind, out string id)
    {
        foreach (var segment in _segments)
        {
            if (segment.Kind != kind) continue;
            id = segment.Id;
            return true;
        }

        id = string.Empty;
        return false;
    }

    /// <summary>本路径是否位于给定祖先之下（含相等）。</summary>
    public bool IsUnder(StateScopePath ancestor)
    {
        ArgumentNullException.ThrowIfNull(ancestor);
        if (ancestor._segments.Length > _segments.Length) return false;

        for (var index = 0; index < ancestor._segments.Length; index++)
        {
            if (_segments[index] != ancestor._segments[index]) return false;
        }

        return true;
    }

    /// <summary>解析规范形（非法 ⇒ false + 空路径；不抛）。</summary>
    public static bool TryParse(string? text, out StateScopePath path)
    {
        path = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Trim().Split('/');
        var segments = new StateScopeSegment[parts.Length];
        for (var index = 0; index < parts.Length; index++)
        {
            var separator = parts[index].IndexOf(':');
            if (separator <= 0 || separator == parts[index].Length - 1) return false;

            if (!TryParseKind(parts[index][..separator], out var kind)) return false;
            if (index > 0 && kind != (StateScopeKind)((int)segments[index - 1].Kind + 1)) return false;

            var id = parts[index][(separator + 1)..];
            if (id.Contains(':')) return false;

            var segment = new StateScopeSegment(kind, id);
            try
            {
                segment.Validate();
            }
            catch (ArgumentException)
            {
                return false;
            }

            segments[index] = segment;
        }

        path = new StateScopePath(segments);
        return true;
    }

    public bool Equals(StateScopePath? other)
        => other is not null && string.Equals(_canonical, other._canonical, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is StateScopePath other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_canonical);

    /// <summary>层级的规范 token（规范形与诊断共用；新增层只改本表）。</summary>
    public static string KindToken(StateScopeKind kind) => kind switch
    {
        StateScopeKind.Process => "process",
        StateScopeKind.Session => "session",
        StateScopeKind.Task => "task",
        StateScopeKind.Run => "run",
        StateScopeKind.Round => "round",
        StateScopeKind.Turn => "turn",
        StateScopeKind.Call => "call",
        StateScopeKind.Step => "step",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "作用域层级未在受控词内。"),
    };

    /// <summary>按 token 反解层级（未声明 ⇒ false）。</summary>
    public static bool TryParseKind(string? token, out StateScopeKind kind)
    {
        kind = default;
        if (string.IsNullOrWhiteSpace(token)) return false;

        foreach (var candidate in Enum.GetValues<StateScopeKind>())
        {
            if (!string.Equals(KindToken(candidate), token.Trim(), StringComparison.Ordinal)) continue;
            kind = candidate;
            return true;
        }

        return false;
    }
}
