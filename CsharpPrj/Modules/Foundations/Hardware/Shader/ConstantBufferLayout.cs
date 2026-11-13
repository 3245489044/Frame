using System.Text;

namespace Modules.Hardware.Shader;

/// <summary>
/// 常量缓冲/结构体的<b>唯一布局事实源</b>：字段表由本类按 <see cref="HlslPackRule"/> 计算偏移与总大小，
/// 同一份描述同时产出 HLSL 声明文本（<see cref="EmitDeclaration"/>）与 CPU 字节写入（<see cref="ConstantBufferData"/>）。
/// <para>禁止在字段表里手写 <c>_pad</c>：填充由打包规则产生，人写填充就是错位事故的起点。</para>
/// </summary>
public sealed class ConstantBufferLayout
{
    private readonly Dictionary<string, int> _indices;

    private ConstantBufferLayout(
        string name, int register, HlslPackRule rule,
        IReadOnlyList<ConstantField> fields, int[] offsets, int size, string source)
    {
        Name = name;
        Register = register;
        Rule = rule;
        Fields = fields;
        Offsets = offsets;
        Size = size;
        Source = source;
        _indices = new Dictionary<string, int>(fields.Count, StringComparer.Ordinal);
        for (var i = 0; i < fields.Count; i++)
        {
            if (!_indices.TryAdd(fields[i].Name, i))
                throw new ArgumentException($"缓冲 '{name}' 出现重复字段名 '{fields[i].Name}'", nameof(fields));
        }
    }

    public string Name { get; }

    /// <summary>
    /// 该布局在 C# 侧的来源文件，用于声明注入时的 <c>#line</c> 回指；为空则声明不带来源标记。
    /// <para>由布局自己携带，避免每个装配点在发射声明时各写一遍来源字符串。</para>
    /// </summary>
    public string Source { get; }

    /// <summary>常量缓冲绑定的寄存器槽（<c>bN</c>）；结构化缓冲为 -1。</summary>
    public int Register { get; }

    public HlslPackRule Rule { get; }
    public IReadOnlyList<ConstantField> Fields { get; }
    public int Size { get; }

    private int[] Offsets { get; }

    /// <summary>构造常量缓冲布局（<see cref="HlslPackRule.ConstantBuffer"/>）。</summary>
    public static ConstantBufferLayout ConstantBuffer(string name, int register, params ConstantField[] fields)
        => ConstantBuffer(name, register, string.Empty, fields);

    /// <summary>构造常量缓冲布局，并登记 C# 侧来源文件（供声明注入时的 <c>#line</c> 回指）。</summary>
    public static ConstantBufferLayout ConstantBuffer(
        string name, int register, string source, params ConstantField[] fields)
    {
        var (offsets, size) = Pack(fields, HlslPackRule.ConstantBuffer);
        return new ConstantBufferLayout(name, register, HlslPackRule.ConstantBuffer, fields, offsets, size, source);
    }

    /// <summary>构造结构化缓冲元素布局（<see cref="HlslPackRule.Structured"/>，用于 <c>StructuredBuffer&lt;T&gt;</c>）。</summary>
    public static ConstantBufferLayout Structured(string name, params ConstantField[] fields)
    {
        var (offsets, size) = Pack(fields, HlslPackRule.Structured);
        return new ConstantBufferLayout(name, -1, HlslPackRule.Structured, fields, offsets, size, string.Empty);
    }

    /// <summary>字段字节偏移（由打包规则计算，不接受手工值）。</summary>
    public int OffsetOf(string fieldName)
    {
        if (!_indices.TryGetValue(fieldName, out var index))
            throw new KeyNotFoundException($"缓冲 '{Name}' 不存在字段 '{fieldName}'");
        return Offsets[index];
    }

    public ConstantField FieldOf(string fieldName)
    {
        if (!_indices.TryGetValue(fieldName, out var index))
            throw new KeyNotFoundException($"缓冲 '{Name}' 不存在字段 '{fieldName}'");
        return Fields[index];
    }

    /// <summary>
    /// 两个布局是否同构：寄存器、总大小、字段名与字段类型逐项一致。
    /// <para>同名但不同构的布局不能同时进入一个着色器程序（会产出两种声明形状）。</para>
    /// </summary>
    public bool HasSameShape(ConstantBufferLayout other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Register != other.Register || Size != other.Size || Fields.Count != other.Fields.Count) return false;

        for (var i = 0; i < Fields.Count; i++)
        {
            if (!string.Equals(Fields[i].Name, other.Fields[i].Name, StringComparison.Ordinal)) return false;

            var mine = Fields[i].Type;
            if (!mine.IsSameAs(other.Fields[i].Type)) return false;
        }

        return true;
    }

    /// <summary><c>float</c> 字段的强类型写值句柄（字段不存在/类型不符在建立句柄时即抛）。</summary>
    public FloatField Float(string fieldName)
    {
        var (field, index) = RequireField(fieldName, HlslType.Float);
        return new FloatField(this, field, index);
    }

    /// <summary><c>int</c> 字段的强类型写值句柄。</summary>
    public IntField Int(string fieldName)
    {
        var (field, index) = RequireField(fieldName, HlslType.Int);
        return new IntField(this, field, index);
    }

    /// <summary><c>uint</c> 字段的强类型写值句柄。</summary>
    public UIntField UInt(string fieldName)
    {
        var (field, index) = RequireField(fieldName, HlslType.UInt);
        return new UIntField(this, field, index);
    }

    /// <summary><c>float2</c> 字段的强类型写值句柄。</summary>
    public Vector2Field Vector2(string fieldName)
    {
        var (field, index) = RequireField(fieldName, HlslType.Float2);
        return new Vector2Field(this, field, index);
    }

    /// <summary><c>float3</c> 字段的强类型写值句柄。</summary>
    public Vector3Field Vector3(string fieldName)
    {
        var (field, index) = RequireField(fieldName, HlslType.Float3);
        return new Vector3Field(this, field, index);
    }

    /// <summary><c>float4</c> 字段的强类型写值句柄。</summary>
    public Vector4Field Vector4(string fieldName)
    {
        var (field, index) = RequireField(fieldName, HlslType.Float4);
        return new Vector4Field(this, field, index);
    }

    /// <summary>行主序 4×4 矩阵字段的强类型写值句柄。</summary>
    public Matrix4x4Field Matrix4x4(string fieldName)
    {
        var (field, index) = RequireField(fieldName, HlslType.Matrix4x4);
        return new Matrix4x4Field(this, field, index);
    }

    private (ConstantField Field, int Index) RequireField(string fieldName, HlslType expected)
    {
        var field = FieldOf(fieldName);
        if (!field.Type.IsSameAs(expected))
        {
            throw new InvalidOperationException(
                $"缓冲 '{Name}' 字段 '{fieldName}' 声明为 {field.Type.HlslName}，"
                + $"不能按 {expected.HlslName} 建立写值句柄");
        }

        return (field, _indices[fieldName]);
    }

    /// <summary>HLSL 声明文本：常量缓冲为 <c>cbuffer</c>，结构化缓冲为 <c>struct</c>。</summary>
    public string EmitDeclaration()
    {
        var sb = new StringBuilder();
        var isBuffer = Rule == HlslPackRule.ConstantBuffer;

        sb.Append(isBuffer ? "cbuffer " : "struct ").Append(Name);
        if (isBuffer) sb.Append(" : register(b").Append(Register).Append(')');
        sb.AppendLine();
        sb.AppendLine("{");
        foreach (var field in Fields)
            sb.Append("    ").Append(field.Type.HlslName).Append(' ').Append(field.Name).AppendLine(";");
        sb.Append(" };".TrimStart());
        return sb.ToString();
    }

    /// <summary>
    /// D3D 常量缓冲的 HLSL 打包：成员若跨 16 字节边界则整体后移到下一个寄存器；
    /// 矩阵以行为单位占 16 字节；总大小向上取整到 16。
    /// </summary>
    private static (int[] Offsets, int Size) Pack(ConstantField[] fields, HlslPackRule rule)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Length == 0)
            throw new ArgumentException("布局至少需要一个字段", nameof(fields));

        var offsets = new int[fields.Length];
        var offset = 0;
        var alignment = 4;

        for (var i = 0; i < fields.Length; i++)
        {
            var type = fields[i].Type;
            var size = type.ByteSize;

            switch (rule)
            {
                case HlslPackRule.ConstantBuffer:
                    if (type.Class == HlslClass.Matrix)
                    {
                        offset = Align(offset, 16);
                    }
                    else if (offset % 16 + size > 16)
                    {
                        offset = Align(offset, 16);
                    }
                    alignment = 16;
                    break;

                case HlslPackRule.Structured:
                    var fieldAlign = type.Class switch
                    {
                        HlslClass.Scalar => 4,
                        HlslClass.Vector => type.Columns * 4,
                        _ => 16,
                    };
                    offset = Align(offset, fieldAlign);
                    alignment = Math.Max(alignment, fieldAlign);
                    break;

                default:
                    throw new InvalidOperationException($"未知打包规则：{rule}");
            }

            offsets[i] = offset;
            offset += size;
        }

        return (offsets, Align(offset, alignment));
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
