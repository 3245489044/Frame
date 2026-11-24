#nullable enable

using System;
using System.Threading;

namespace UiBackend.Html;

/// <summary>
/// 位置/文案读取端口（声明面唯一消费契约）：框架只声明"怎么取"，实现由宿主提供。
/// <para>签名与既有 <c>UiLocCatalog</c> 逐字一致；<see cref="Number"/>/<see cref="Constant"/> 未声明即抛
/// （禁静默降级为 0/空串）。</para>
/// </summary>
public interface IUiLocText
{
    /// <summary>声明指纹（并入页面稳定指纹）。</summary>
    string Fingerprint { get; }

    /// <summary>装配诊断（null = 正常）。</summary>
    string? Diagnostic { get; }

    /// <summary>装配期自检（组合根调用一次）。</summary>
    void EnsureReady();

    /// <summary>loc → 文案（未声明 ⇒ 可见占位 + 诊断）。</summary>
    string Text(string loc, params object?[] args);

    /// <summary>loc → 文案（未声明 ⇒ null，不记诊断）。</summary>
    string? TryText(string loc);

    /// <summary>loc → 模板键（未声明 ⇒ null）。</summary>
    string? Template(string loc);

    /// <summary>loc → 叶子写回键（模板 + keyContext）。</summary>
    string? LeafKey(string loc, string keyContext);

    /// <summary>状态受控词 → 呈现类（声明缺失 ⇒ 占位类 + 诊断）。</summary>
    string Class(string loc, string? value);

    /// <summary>loc → 数值常量（未声明/非数值 ⇒ 抛）。</summary>
    int Number(string loc);

    /// <summary>loc → 数值常量（未声明 ⇒ null）。</summary>
    int? TryNumber(string loc);

    /// <summary>loc → 字符串常量（未声明 ⇒ 抛）。</summary>
    string Constant(string loc);
}

/// <summary>
/// 位置/文案门面（框架侧唯一读取入口）：宿主经 <see cref="Configure"/> 注入实现；
/// 未注入 ⇒ fail-fast（禁静默返回空串/0，<c>AX.NoSilentOutlet</c> 的 T 出口）。
/// </summary>
public static class UiLocText
{
    private static IUiLocText _current = Unset.Instance;

    /// <summary>当前实现（未注入 = <see cref="Unset"/>）。</summary>
    public static IUiLocText Current => Volatile.Read(ref _current);

    /// <summary>注入实现（重复调用 = 同源覆盖；null ⇒ 重置为未注入）。</summary>
    public static void Configure(IUiLocText? provider)
        => Volatile.Write(ref _current, provider ?? (IUiLocText)Unset.Instance);

    /// <summary>重置为未注入（测试/换档）。</summary>
    public static void Reset() => Volatile.Write(ref _current, Unset.Instance);

    public static string Fingerprint => Current.Fingerprint;

    public static string? Diagnostic => Current.Diagnostic;

    public static void EnsureReady() => Current.EnsureReady();

    public static string Text(string loc, params object?[] args) => Current.Text(loc, args);

    public static string? TryText(string loc) => Current.TryText(loc);

    public static string? Template(string loc) => Current.Template(loc);

    public static string? LeafKey(string loc, string keyContext) => Current.LeafKey(loc, keyContext);

    public static string Class(string loc, string? value) => Current.Class(loc, value);

    public static int Number(string loc) => Current.Number(loc);

    public static int? TryNumber(string loc) => Current.TryNumber(loc);

    public static string Constant(string loc) => Current.Constant(loc);

    private sealed class Unset : IUiLocText
    {
        internal static readonly Unset Instance = new();

        public string Fingerprint => string.Empty;

        public string? Diagnostic => "ui-loc-provider-unset";

        public void EnsureReady() => throw Unbound();

        public string Text(string loc, params object?[] args) => throw Unbound();

        public string? TryText(string loc) => null;

        public string? Template(string loc) => null;

        public string? LeafKey(string loc, string keyContext) => keyContext;

        public string Class(string loc, string? value) => throw Unbound();

        public int Number(string loc) => throw Unbound();

        public int? TryNumber(string loc) => null;

        public string Constant(string loc) => throw Unbound();

        private static InvalidOperationException Unbound()
            => new("ui-loc-provider-unset（宿主未注入 IUiLocText：取文案/常量必须先注册）");
    }
}
