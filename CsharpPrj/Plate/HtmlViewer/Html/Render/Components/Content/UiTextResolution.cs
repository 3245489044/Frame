#nullable enable

using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 文本解析链（唯一实现）：运行期覆盖 → 装配期页面文案 → 声明值。
/// <para>三态判据：**空白串不算命中**（否则空覆盖会静默压掉声明文案，违反「空态/缺值不压平」）。
/// 全部未命中 ⇒ null（缺值出口由调用方按 <c>AX.NoSilentOutlet</c> 决定 T/N/D/U，本类不替调用方选出口）。</para>
/// <para>零 I/O、零领域词：覆盖端口由调用方注入；后两级只是字符串参数（框架不读声明面）。</para>
/// </summary>
public static class UiTextResolution
{
    /// <summary>按优先级解析文本槽值（覆盖 &gt; 页面文案 &gt; 声明值）。</summary>
    /// <param name="overlay">运行期覆盖端口（null ⇒ 跳过该级）。</param>
    /// <param name="id">文本槽身份。</param>
    /// <param name="pageLabel">装配期页面文案（<c>page.labels.*</c>）。</param>
    /// <param name="declaredText">声明值（loc 文本）。</param>
    public static string? Resolve(
        IUiTextOverlay? overlay,
        UiTextSlotId id,
        string? pageLabel,
        string? declaredText)
        => FirstNonEmpty(overlay?.TryGet(id), pageLabel, declaredText);

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate)) return candidate;
        }

        return null;
    }
}
