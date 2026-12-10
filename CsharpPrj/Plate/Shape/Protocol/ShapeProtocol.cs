using System.Buffers.Binary;

namespace PlateShape.Protocol;

/// <summary>
/// 跨界协议（Shape 内核 ↔ JS）：请求/响应都是紧凑小端二进制，不用 JSON。
/// <para>
/// 为什么不用 JSON：这是每帧/每次烘焙要过几万点的通道，JSON 的解析开销和浮点往返格式化会
/// 直接吃掉收益，而且文本格式的版本漂移更难发现。二进制布局是**显式契约**，两头各有一份常量，
/// 由 <see cref="AbiVersion"/> 把关。
/// </para>
/// <para>
/// 布局约定：
/// <code>
/// 请求: [int32 op][payload…]
/// 响应: [int32 status][int32 bytes][payload…]   status 0 = 成功，负 = 错误码
/// </code>
/// op 的载荷由各算子自己定义，但一律用 <see cref="Writer"/> / <see cref="Reader"/> 读写，
/// 保证字节序与对齐只有一处真源。
/// </para>
/// </summary>
public static class ShapeProtocol
{
    /// <summary>协议版本；改动任何算子的载荷布局或基本体语义都必须 +1（JS 侧启动即校验）。</summary>
    public const int AbiVersion = 6;

    public const int StatusOk = 0;
    public const int StatusBadOp = -1;
    public const int StatusBadPayload = -2;
    public const int StatusBufferTooSmall = -3;
    public const int StatusInvalidInput = -4;
    public const int StatusInternal = -5;

    /// <summary>ping：返回 (abiVersion, opCount)，用于加载后自检。</summary>
    public const int OpPing = 0;

    /// <summary>剖面采样：控制点行 → 等参数位置采样行。</summary>
    public const int OpSampleProfile = 1;

    /// <summary>剖面反解：目标轮廓点 → 控制站纵坐标（带二阶差分正则与下界约束）。</summary>
    public const int OpFitProfile = 2;

    /// <summary>隐式装配：基本体场 → 等值面网格（位置/法线/材质标签）。</summary>
    public const int OpImplicitMesh = 3;

    public const int OpCount = 4;

    /// <summary>小端写入器（按需扩容，单次调用内复用）。</summary>
    public sealed class Writer
    {
        private byte[] _buffer;
        private int _length;

        public Writer(int capacity = 256)
        {
            _buffer = new byte[Math.Max(16, capacity)];
        }

        public int Length => _length;

        public ReadOnlySpan<byte> Span => _buffer.AsSpan(0, _length);

        public void Reset() => _length = 0;

        public void Int32(int value)
        {
            Ensure(4);
            BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length), value);
            _length += 4;
        }

        public void Double(double value)
        {
            Ensure(8);
            BinaryPrimitives.WriteDoubleLittleEndian(_buffer.AsSpan(_length), value);
            _length += 8;
        }

        private void Ensure(int extra)
        {
            if (_length + extra <= _buffer.Length)
            {
                return;
            }

            int next = Math.Max(_buffer.Length * 2, _length + extra);
            Array.Resize(ref _buffer, next);
        }
    }

    /// <summary>小端读取器：越界一律抛，由宿主转成错误码（不静默返回 0）。</summary>
    public readonly ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _span;
        private readonly int _offset;

        public Reader(ReadOnlySpan<byte> span, int offset = 0)
        {
            _span = span;
            _offset = offset;
        }

        public int Int32(ref int cursor)
        {
            var slice = _span.Slice(_offset + cursor, 4);
            cursor += 4;
            return BinaryPrimitives.ReadInt32LittleEndian(slice);
        }

        public double Double(ref int cursor)
        {
            var slice = _span.Slice(_offset + cursor, 8);
            cursor += 8;
            return BinaryPrimitives.ReadDoubleLittleEndian(slice);
        }

        public double[] Doubles(ref int cursor, int count)
        {
            var result = new double[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = Double(ref cursor);
            }

            return result;
        }
    }
}

