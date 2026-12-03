#nullable enable

using System.Collections.Generic;
using Common.Diagnostics;

namespace Common.PlaceholderFramework.Core;

/// <summary>
/// 聚合原语的 **PlaceholderFramework 转发面**（唯一实现已下移 <see cref="Common.Diagnostics.LogAggregatePolicy"/>）。
/// <para>为什么保留本类：既有调用点/测试按 <c>LogAggregatePolicy.Accept(def, …)</c> 使用，
/// 转发层把「词表定义 + 字段取值 + artifact 存储」投影成 BasicMethod 原语的入参，避免第二套窗口实现。</para>
/// </summary>
public static class LogAggregatePolicy
{
    public const int MaxDetailLines = Common.Diagnostics.LogAggregatePolicy.MaxDetailLines;

    public static int PendingBuckets => Common.Diagnostics.LogAggregatePolicy.PendingBuckets;

    /// <summary>按词表定义接收一个实例项（去重键与字段取值在本层按单源完成）。</summary>
    public static void Accept(
        LogMessageDef def,
        string keyPrefix,
        string msgId,
        IReadOnlyDictionary<string, object?>? raw,
        string renderedMessage,
        Action<string> emit)
    {
        var contract = def.Aggregate;
        if (contract is null) return;

        var key = LogFactKey.Of(keyPrefix, msgId, LogValueText.SubjectOf(def.FactKeyFields, raw));
        var fields = contract.Distinct;
        var values = new string[fields.Count];
        for (var i = 0; i < fields.Count; i++) values[i] = LogValueText.FieldOf(raw, fields[i]);

        Common.Diagnostics.LogAggregatePolicy.Accept(
            contract, key, fields, values, renderedMessage, emit, WriteArtifact);
    }

    public static void FlushAll() => Common.Diagnostics.LogAggregatePolicy.FlushAll();

    public static void Reset() => Common.Diagnostics.LogAggregatePolicy.Reset();

    /// <summary>明细外置到统一 artifact 存储（失败 ⇒ null，聚合行显式 <c>artifactRef=unavailable</c>）。</summary>
    private static LogAggregateArtifact? WriteArtifact(IReadOnlyList<string> details)
    {
        var artifact = LogArtifactStore.TryWrite("aggregate", string.Join(System.Environment.NewLine, details));
        return artifact is null
            ? null
            : new LogAggregateArtifact(artifact.Reference, artifact.Bytes, artifact.Lines, artifact.Fingerprint);
    }
}
