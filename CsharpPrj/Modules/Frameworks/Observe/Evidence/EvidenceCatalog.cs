using System;
using System.Threading;

namespace Modules.Observe.Evidence;

/// <summary>
/// 证据源目录：装配期登记、采集期只按下标读取。
/// <para>槽位数组一次预分配，登记只占空槽；超出容量或同名异形直接抛，不静默覆盖/丢弃
/// （«axioms:AX.NoSilentOutlet»）。</para>
/// <para>并发边界：登记由 <see cref="Register"/> 串行化，且先写满字段再推进 <see cref="Count"/>；
/// 采集侧在登记完成后只读，以 Count 为界，不存在「边写边读」窗口。</para>
/// </summary>
public static class EvidenceCatalog
{
    /// <summary>源槽位上限。</summary>
    public const int SourceCapacity = 64;

    /// <summary>单源 subject 分桶上限。</summary>
    public const int MaxSubjectsPerSource = 32;

    private static readonly object RegistrationGate = new();

    private static readonly string[] Names = new string[SourceCapacity];
    private static readonly EvidenceKind[] Kinds = new EvidenceKind[SourceCapacity];
    private static readonly int[] SubjectCapacities = new int[SourceCapacity];
    private static readonly EvidenceCriterion[] Criteria = new EvidenceCriterion[SourceCapacity];
    private static readonly string[] Recomputes = new string[SourceCapacity];

    private static int _count;

    /// <summary>已登记源数；采集侧可见边界。</summary>
    public static int Count => Volatile.Read(ref _count);

    /// <summary>
    /// 登记一个源。同名同形可重入并返回既有槽位；同名异形或超出容量直接抛。
    /// <para>缺任一不可判定要素（名/类型/容量/合格判据/复算命令）都在装配期失败，不留到采集期。</para>
    /// </summary>
    public static EvidenceSourceId Register(in EvidenceDeclaration declaration)
    {
        ValidateDeclaration(in declaration);

        lock (RegistrationGate)
        {
            int count = _count;
            for (int i = 0; i < count; i++)
            {
                if (!string.Equals(Names[i], declaration.Name, StringComparison.Ordinal))
                    continue;

                if (Kinds[i] != declaration.Kind
                    || SubjectCapacities[i] != declaration.SubjectCapacity
                    || Criteria[i] != declaration.Criterion
                    || !string.Equals(Recomputes[i], declaration.Recompute, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"证据源 '{declaration.Name}' 已按不同形状登记，禁止静默覆盖。");
                }

                return new EvidenceSourceId(i);
            }

            if (count >= SourceCapacity)
            {
                throw new InvalidOperationException(
                    $"证据源目录已达容量上限 {SourceCapacity}（'{declaration.Name}' 无法登记）。");
            }

            Names[count] = declaration.Name;
            Kinds[count] = declaration.Kind;
            SubjectCapacities[count] = declaration.SubjectCapacity;
            Criteria[count] = declaration.Criterion;
            Recomputes[count] = declaration.Recompute;
            Volatile.Write(ref _count, count + 1);
            return new EvidenceSourceId(count);
        }
    }

    /// <summary>源名（仅报告/诊断期读取，采集期不调用）。</summary>
    public static string NameOf(EvidenceSourceId id)
    {
        ValidateId(id);
        return Names[id.Value];
    }

    /// <summary>源声明副本；越界直接抛，不返回虚构默认值。</summary>
    public static EvidenceDeclaration DeclarationOf(EvidenceSourceId id)
    {
        ValidateId(id);
        return new EvidenceDeclaration(
            Names[id.Value],
            Kinds[id.Value],
            SubjectCapacities[id.Value],
            Criteria[id.Value],
            Recomputes[id.Value]);
    }

    /// <summary>采集器构造期读取 subject 容量；登记已完成，不再加锁。</summary>
    internal static int SubjectCapacityOf(int slot) => SubjectCapacities[slot];

    private static void ValidateId(EvidenceSourceId id)
    {
        int index = id.Value;
        if ((uint)index >= (uint)Volatile.Read(ref _count))
            throw new ArgumentOutOfRangeException(nameof(id), id.Value, "证据源未登记。");
    }

    private static void ValidateDeclaration(in EvidenceDeclaration declaration)
    {
        if (string.IsNullOrWhiteSpace(declaration.Name))
            throw new ArgumentException("证据源名不得为空。", nameof(declaration));

        if (!Enum.IsDefined(declaration.Kind))
            throw new ArgumentOutOfRangeException(nameof(declaration), declaration.Kind, "未知证据源类型。");

        if (declaration.SubjectCapacity is < 1 or > MaxSubjectsPerSource)
        {
            throw new ArgumentOutOfRangeException(
                nameof(declaration), declaration.SubjectCapacity,
                $"subject 容量须在 [1,{MaxSubjectsPerSource}]。");
        }

        if (!declaration.Criterion.IsWellFormed)
            throw new ArgumentException("判据不合格（数值/枚举/容差/样本下限/趋势配置），不得登记。", nameof(declaration));

        if (string.IsNullOrWhiteSpace(declaration.Recompute))
            throw new ArgumentException("复算命令不得为空（macrogate 要求可机械复算）。", nameof(declaration));
    }
}
