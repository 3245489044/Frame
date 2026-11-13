namespace Modules.Hardware.Shader;

/// <summary>
/// 布局中的<b>已解析字段</b>：绑定到一个具体 <see cref="ConstantBufferLayout"/> 的字段索引与字节偏移。
/// <para>
/// 由 <see cref="ConstantBufferLayout"/> 的访问器工厂创建（<c>Float</c>/<c>Vector4</c>/…），
/// 创建时即校验字段存在且类型匹配；此后按名写值的字符串键不再出现在调用方。
/// </para>
/// </summary>
public abstract class ConstantFieldHandle
{
    private protected ConstantFieldHandle(ConstantBufferLayout layout, ConstantField field, int index)
    {
        Layout = layout;
        Field = field;
        Index = index;
        Offset = layout.OffsetOf(field.Name);
    }

    public ConstantBufferLayout Layout { get; }
    public ConstantField Field { get; }
    public string Name => Field.Name;
    public HlslType Type => Field.Type;

    /// <summary>字段在布局中的下标（写值完整性计数用）。</summary>
    public int Index { get; }

    /// <summary>字段字节偏移（由布局打包规则计算）。</summary>
    public int Offset { get; }

    public override string ToString() => Layout.Name + "." + Name;
}

/// <summary><c>float</c> 标量字段。</summary>
public sealed class FloatField : ConstantFieldHandle
{
    internal FloatField(ConstantBufferLayout layout, ConstantField field, int index) : base(layout, field, index) { }
}

/// <summary><c>int</c> 标量字段。</summary>
public sealed class IntField : ConstantFieldHandle
{
    internal IntField(ConstantBufferLayout layout, ConstantField field, int index) : base(layout, field, index) { }
}

/// <summary><c>uint</c> 标量字段。</summary>
public sealed class UIntField : ConstantFieldHandle
{
    internal UIntField(ConstantBufferLayout layout, ConstantField field, int index) : base(layout, field, index) { }
}

/// <summary><c>float2</c> 字段。</summary>
public sealed class Vector2Field : ConstantFieldHandle
{
    internal Vector2Field(ConstantBufferLayout layout, ConstantField field, int index) : base(layout, field, index) { }
}

/// <summary><c>float3</c> 字段。</summary>
public sealed class Vector3Field : ConstantFieldHandle
{
    internal Vector3Field(ConstantBufferLayout layout, ConstantField field, int index) : base(layout, field, index) { }
}

/// <summary><c>float4</c> 字段。</summary>
public sealed class Vector4Field : ConstantFieldHandle
{
    internal Vector4Field(ConstantBufferLayout layout, ConstantField field, int index) : base(layout, field, index) { }
}

/// <summary>行主序 4×4 矩阵字段。</summary>
public sealed class Matrix4x4Field : ConstantFieldHandle
{
    internal Matrix4x4Field(ConstantBufferLayout layout, ConstantField field, int index) : base(layout, field, index) { }
}
