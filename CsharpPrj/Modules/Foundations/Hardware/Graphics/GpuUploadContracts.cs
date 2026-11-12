using System;

namespace Modules.Hardware.Graphics;

/// <summary>上传载荷类型。</summary>
public enum UploadKind
{
    VertexBuffer,
    IndexBuffer,
    StructuredBuffer,
    Texture,
    ConstantBuffer
}

/// <summary>
/// 一条上传命令：数据所有权随命令转移（<see cref="ReadOnlyMemory{T}"/> 由入队方保证不再复写）。
/// <para>只描述"写哪里、写多少"，不描述后端 API 调用；后端实现决定 staging/Map 策略。</para>
/// </summary>
public readonly record struct UploadCommand(
    UploadKind Kind,
    long DestinationId,
    long OffsetBytes,
    ReadOnlyMemory<byte> Data,
    int Stride,
    bool Critical)
{
    public int ByteCount => Data.Length;
}

/// <summary>
/// 上传字节账快照：<see cref="EnqueuedBytes"/> = <see cref="SubmittedBytes"/> + <see cref="DroppedBytes"/> + <see cref="PendingBytes"/>。
/// <para>任何后端都必须闭合这条恒等式；命令条数与字节数用同一集合定义，禁止只给其中一个分母。</para>
/// </summary>
public readonly record struct UploadByteLedger(
    long EnqueuedBytes,
    long SubmittedBytes,
    long DroppedBytes,
    long PendingBytes)
{
    public bool IsBalanced => EnqueuedBytes == SubmittedBytes + DroppedBytes + PendingBytes;
}

/// <summary>
/// GPU 上传队列：把"逐块即时创建/更新"收敛为帧内批量 + 分段提交。
/// <para><see cref="Pump"/> 由 EngineIo 车道调用；耗时上限由帧账本的 <c>GpuUploadBytes</c> 通道核算。</para>
/// </summary>
public interface IGpuUploadQueue
{
    void Enqueue(in UploadCommand command);

    /// <summary>消费至多 <paramref name="maxItems"/> 条、至多 <paramref name="maxMilliseconds"/> 毫秒；返回实际消费数。</summary>
    int Pump(int maxItems, double maxMilliseconds);

    long PendingBytes { get; }

    int PendingCount { get; }
}
