using System;

namespace Modules.Node.Projection;

/// <summary>
/// 覆写键派生策略（通用；宿主注入）：基础记录键 → 覆写记录键。
/// <para>
/// 框架不解析任何域键文法：策略由宿主以委托提供（唯一实现点 = 宿主键单源），
/// 框架只负责「派生失败 ⇒ 显式原因」（禁静默回落基底键）。
/// </para>
/// </summary>
public sealed class OverlayKeyStrategy
{
    private readonly Func<string, string?> _derive;

    private OverlayKeyStrategy(Func<string, string?> derive) => _derive = derive;

    /// <summary>按宿主委托构造（委托须返回可解析键；不可解析 ⇒ null）。</summary>
    public static OverlayKeyStrategy For(Func<string, string?> derive)
        => new(derive ?? throw new ArgumentNullException(nameof(derive)));

    /// <summary>派生覆写键；<c>false</c> ⇒ 基底键不可识别（调用方须显式拒绝/可见化）。</summary>
    /// <param name="baseKey">基础记录键。</param>
    /// <param name="overlayKey">覆写记录键。</param>
    public bool TryDerive(string baseKey, out string overlayKey)
    {
        overlayKey = string.Empty;
        if (string.IsNullOrWhiteSpace(baseKey)) return false;
        var derived = _derive(baseKey);
        if (string.IsNullOrWhiteSpace(derived)) return false;
        overlayKey = derived!;
        return true;
    }
}
