using FrameworkAbstractions.Controls;

namespace CommandFramework.Abstractions;

/// <summary>
/// 结构化表格值：命令返回值，穿过「ToString → 字符串写回 → 值契约」管线后由 listview 还原为多列行。
/// <para>协议：前缀 <see cref="TConfig.TableProtocol.Prefix"/> + 行单元格 JSON（单一真源在 TConfig）。
/// 值契约检测到前缀 ⇒ 按声明列数填 SubItems；无前缀 ⇒ 回落旧的「多行文本 → 单列」路径（零回归）。</para>
/// <para><see cref="ListData"/> 与 <see cref="TableData"/> 的分工：单列文本清单用 ListData（不变）；
/// 需要列结构（表格/台账/配置清单）用 TableData。</para>
/// </summary>
public sealed class TableData : IControlValue
{
    public const string ProtocolPrefix = TConfig.TableProtocol.Prefix;

    public IReadOnlyList<string[]> Rows { get; }

    public int Count => Rows.Count;

    public bool IsEmpty => Rows.Count == 0;

    public TableData(IEnumerable<string[]>? rows)
    {
        Rows = rows?.Select(r => r ?? Array.Empty<string>()).ToArray() ?? Array.Empty<string[]>();
    }

    public static TableData FromRows(IEnumerable<string[]>? rows) => new(rows);

    public static TableData Empty { get; } = new(Array.Empty<string[]>());

    public string Serialize() => TConfig.TableProtocol.Build(Rows);

    public override string ToString() => Serialize();

    /// <summary>协议判别（与值契约侧同一实现）。</summary>
    public static bool IsProtocol(string? text) => TConfig.TableProtocol.IsProtocol(text);

    /// <summary>协议解析（rows = 行 × 单元格）；非协议/坏件返回 null。</summary>
    public static IReadOnlyList<string[]>? Parse(string? text) => TConfig.TableProtocol.Parse(text);
}
