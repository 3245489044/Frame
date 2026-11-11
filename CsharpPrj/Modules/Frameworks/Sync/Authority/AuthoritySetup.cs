namespace Modules.Sync.Authority;

/// <summary>
/// 剧本级初始化输入：只允许在第一个决策 tick 之前应用一次（见 <see cref="AuthorityTickLoop.ApplySetup"/>）。
/// <para>替代原先散装的 <c>SetExtractActive</c> / <c>ResetHp</c>，把“谁在什么时候能写”变成执行期约束。</para>
/// </summary>
public readonly record struct AuthoritySetup(bool ExtractActive, int? Hp = null);
