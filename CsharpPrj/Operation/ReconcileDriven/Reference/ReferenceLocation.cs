namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 引用位置（<b>可变层</b>）：<c>RootName</c> + <c>RelPath</c> + 内容摘要。
/// <para>位置是 <see cref="ReferenceId"/> 的**求解结果**，不是身份的一部分：位置变只更新本记录（C2），身份不变。</para>
/// </summary>
/// <param name="RootName">逻辑根名（布局声明的 role/root 键；禁绝对盘符路径）。</param>
/// <param name="RelPath">相对根的路径（正斜杠归一；禁以盘符开头）。</param>
/// <param name="ContentHash">内容指纹（SHA256 十六进制；null/空 = 未采集，不得据此判「无漂移」）。</param>
public sealed record ReferenceLocation(string RootName, string RelPath, string? ContentHash = null)
{
    /// <summary>位置是否可参与判定（根名与相对路径均非空）。</summary>
    public bool IsWellFormed
        => !string.IsNullOrWhiteSpace(RootName) && !string.IsNullOrWhiteSpace(RelPath);
}
