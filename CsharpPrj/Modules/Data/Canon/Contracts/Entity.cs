namespace Modules.Canon;

/// <summary>
/// 实体（golden record）：身份 + 容器 + 正文 + 版本坐标。
/// <para><see cref="Body"/> 是不透明正文（本内核不解释结构）；<see cref="Version"/> 中的 Digest 由调用方按内容计算。</para>
/// </summary>
public sealed record Entity(EntityId Id, string? Container, string Body, DocumentVersion Version)
{
    /// <summary>内容指纹是否与版本坐标一致（空 Digest ⇒ 未计算，按未对齐处理）。</summary>
    public bool IsVersioned => Version.IsUsableBase;
}
