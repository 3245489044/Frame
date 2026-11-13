namespace Modules.Hardware.Shader;

/// <summary>
/// 按布局写值，且<b>只有全部字段都写过才给得出字节</b>。
/// <para>
/// <see cref="Build"/> 是唯一的出口：漏写任意字段在构造期即抛（列出缺哪些字段），
/// 不会退化成「GPU 读到静默 0」。字段以强类型句柄指定，拼错或类型不符在编译期/建立句柄时失败。
/// </para>
/// </summary>
public sealed class ConstantBufferWriter
{
    private readonly ConstantBufferData _data;
    private readonly bool[] _written;

    public ConstantBufferWriter(ConstantBufferLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Layout = layout;
        _data = new ConstantBufferData(layout);
        _written = new bool[layout.Fields.Count];
    }

    public ConstantBufferLayout Layout { get; }

    public ConstantBufferWriter Set(FloatField field, float value)
    {
        Mark(field);
        _data.Set(field, value);
        return this;
    }

    public ConstantBufferWriter Set(IntField field, int value)
    {
        Mark(field);
        _data.Set(field, value);
        return this;
    }

    public ConstantBufferWriter Set(UIntField field, uint value)
    {
        Mark(field);
        _data.Set(field, value);
        return this;
    }

    public ConstantBufferWriter Set(Vector2Field field, float x, float y)
    {
        Mark(field);
        _data.Set(field, x, y);
        return this;
    }

    public ConstantBufferWriter Set(Vector3Field field, float x, float y, float z)
    {
        Mark(field);
        _data.Set(field, x, y, z);
        return this;
    }

    public ConstantBufferWriter Set(Vector4Field field, float x, float y, float z, float w)
    {
        Mark(field);
        _data.Set(field, x, y, z, w);
        return this;
    }

    public ConstantBufferWriter Set(Matrix4x4Field field, ReadOnlySpan<float> rowMajor16)
    {
        Mark(field);
        _data.Set(field, rowMajor16);
        return this;
    }

    /// <summary>闭合写入：每个字段都必须被写过，否则抛（这正是不允许「漏写静默为 0」的落点）。</summary>
    public ConstantBufferData Build()
    {
        List<string>? missing = null;
        for (var i = 0; i < _written.Length; i++)
        {
            if (_written[i]) continue;
            (missing ??= new List<string>()).Add(Layout.Fields[i].Name);
        }

        if (missing is not null)
        {
            throw new InvalidOperationException(
                $"缓冲 '{Layout.Name}' 未写字段：{string.Join(", ", missing)}（漏写会让 GPU 读到 0）");
        }

        return _data;
    }

    private void Mark(ConstantFieldHandle field)
    {
        if (!ReferenceEquals(field.Layout, Layout))
        {
            throw new ArgumentException(
                $"句柄 '{field}' 属于缓冲 '{field.Layout.Name}'，不能写入缓冲 '{Layout.Name}'", nameof(field));
        }

        _written[field.Index] = true;
    }
}
