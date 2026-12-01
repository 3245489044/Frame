using System.Globalization;
using Plate.DslMethod.Usharp;

namespace Operation.DataStoreDriven.Abstractions;

/// <summary>
/// 节点载荷单元格读取（唯一实现）：`UsharpRecord` 字段 → 标量 → 文本/整数。
/// <para>纪律：字段缺省一律空串/0（读侧不抛）；调用方需要「缺省可辨」时用 <see cref="Scalar"/> 判 null。</para>
/// </summary>
public static class NodePayload
{
    /// <summary>载荷按记录形态取出；非记录（或缺省）⇒ null。</summary>
    public static UsharpRecord? Record(UsharpValue? payload) => payload as UsharpRecord;

    /// <summary>取非 null 标量；缺字段 / 非标量 / 显式 null ⇒ null。</summary>
    public static UsharpScalar? Scalar(UsharpRecord? payload, string name)
        => payload is not null
           && payload.TryGet(name, out var value)
           && value is UsharpScalar { Kind: not UsharpScalarKind.Null } scalar
            ? scalar
            : null;

    /// <summary>文本字段；缺省 ⇒ 空串。</summary>
    public static string Str(UsharpRecord? payload, string name)
        => Scalar(payload, name)?.Text ?? string.Empty;

    /// <summary>整数字段（不变文化）；缺省/不可解析 ⇒ 0。</summary>
    public static int Int(UsharpRecord? payload, string name)
        => int.TryParse(Str(payload, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;

    /// <summary>长整数字段（不变文化）；缺省/不可解析 ⇒ 0。</summary>
    public static long Long(UsharpRecord? payload, string name)
        => long.TryParse(Str(payload, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0L;
}
