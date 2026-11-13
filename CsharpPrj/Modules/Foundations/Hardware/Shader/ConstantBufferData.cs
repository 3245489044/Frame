using System.Buffers.Binary;

namespace Modules.Hardware.Shader;

/// <summary>
/// 按 <see cref="ConstantBufferLayout"/> 的偏移写值。字段名拼错、类型不符、越界一律显式抛，
/// 不再依赖调用方手写字节偏移。
/// <para>
/// 两种写法：字符串键（<c>SetFloat("Rect", …)</c>，名在运行期解析）与
/// 强类型句柄（<c>Set(SurfaceItemLayout.Rect, …)</c>，名在编译期绑定）。
/// 需要「漏写 = 失败」的路径请走 <see cref="ConstantBufferWriter"/>。
/// </para>
/// </summary>
public sealed class ConstantBufferData
{
    private readonly ConstantBufferLayout _layout;
    private readonly byte[] _bytes;

    public ConstantBufferData(ConstantBufferLayout layout)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _bytes = new byte[layout.Size];
    }

    public ConstantBufferLayout Layout => _layout;
    public int Size => _layout.Size;
    public ReadOnlySpan<byte> Bytes => _bytes;

    public ConstantBufferData SetFloat(string fieldName, float value)
    {
        WriteFloat(Resolve(fieldName, HlslType.Float), value);
        return this;
    }

    public ConstantBufferData SetInt(string fieldName, int value)
    {
        WriteInt(Resolve(fieldName, HlslType.Int), value);
        return this;
    }

    public ConstantBufferData SetUInt(string fieldName, uint value)
    {
        WriteUInt(Resolve(fieldName, HlslType.UInt), value);
        return this;
    }

    public ConstantBufferData SetVector2(string fieldName, float x, float y)
    {
        WriteFloats(Resolve(fieldName, HlslType.Float2), stackalloc[] { x, y });
        return this;
    }

    public ConstantBufferData SetVector3(string fieldName, float x, float y, float z)
    {
        WriteFloats(Resolve(fieldName, HlslType.Float3), stackalloc[] { x, y, z });
        return this;
    }

    public ConstantBufferData SetVector4(string fieldName, float x, float y, float z, float w)
    {
        WriteFloats(Resolve(fieldName, HlslType.Float4), stackalloc[] { x, y, z, w });
        return this;
    }

    /// <summary>写入行主序 4×4 矩阵（16 个 float，行优先排列，与 HLSL <c>row_major</c> 一致）。</summary>
    public ConstantBufferData SetMatrix4x4(string fieldName, ReadOnlySpan<float> rowMajor16)
    {
        var offset = Resolve(fieldName, HlslType.Matrix4x4);
        if (rowMajor16.Length != 16)
            throw new ArgumentException($"矩阵字段 '{fieldName}' 需要 16 个分量，实际 {rowMajor16.Length}", nameof(rowMajor16));

        WriteFloats(offset, rowMajor16);
        return this;
    }

    public ConstantBufferData Set(FloatField field, float value)
    {
        WriteFloat(Resolve(field), value);
        return this;
    }

    public ConstantBufferData Set(IntField field, int value)
    {
        WriteInt(Resolve(field), value);
        return this;
    }

    public ConstantBufferData Set(UIntField field, uint value)
    {
        WriteUInt(Resolve(field), value);
        return this;
    }

    public ConstantBufferData Set(Vector2Field field, float x, float y)
    {
        WriteFloats(Resolve(field), stackalloc[] { x, y });
        return this;
    }

    public ConstantBufferData Set(Vector3Field field, float x, float y, float z)
    {
        WriteFloats(Resolve(field), stackalloc[] { x, y, z });
        return this;
    }

    public ConstantBufferData Set(Vector4Field field, float x, float y, float z, float w)
    {
        WriteFloats(Resolve(field), stackalloc[] { x, y, z, w });
        return this;
    }

    public ConstantBufferData Set(Matrix4x4Field field, ReadOnlySpan<float> rowMajor16)
    {
        if (rowMajor16.Length != 16)
            throw new ArgumentException($"矩阵字段 '{field}' 需要 16 个分量，实际 {rowMajor16.Length}", nameof(rowMajor16));

        WriteFloats(Resolve(field), rowMajor16);
        return this;
    }

    private int Resolve(string fieldName, HlslType expectedType)
    {
        var field = _layout.FieldOf(fieldName);
        if (!field.Type.IsSameAs(expectedType))
            throw new InvalidOperationException(
                $"缓冲 '{_layout.Name}' 字段 '{fieldName}' 声明为 {field.Type.HlslName}，"
                + $"不接受按 {expectedType.HlslName} 写入");

        return _layout.OffsetOf(fieldName);
    }

    private int Resolve(ConstantFieldHandle field)
    {
        if (!ReferenceEquals(field.Layout, _layout))
            throw new ArgumentException(
                $"句柄 '{field}' 属于缓冲 '{field.Layout.Name}'，不能写入缓冲 '{_layout.Name}'", nameof(field));

        return field.Offset;
    }

    private void WriteFloat(int offset, float value)
        => BinaryPrimitives.WriteSingleLittleEndian(_bytes.AsSpan(offset), value);

    private void WriteInt(int offset, int value)
        => BinaryPrimitives.WriteInt32LittleEndian(_bytes.AsSpan(offset), value);

    private void WriteUInt(int offset, uint value)
        => BinaryPrimitives.WriteUInt32LittleEndian(_bytes.AsSpan(offset), value);

    private void WriteFloats(int offset, ReadOnlySpan<float> values)
    {
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(_bytes.AsSpan(offset + i * 4), values[i]);
    }
}
