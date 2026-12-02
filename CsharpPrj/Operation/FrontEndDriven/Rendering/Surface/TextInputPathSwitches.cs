#nullable enable

using System;

namespace FrontEndDriven.InputSurface;

/// <summary>
/// 文本输入路径的临时开关（C3 起 P2b 默认开启；C4 接入正式配置后删除）。
/// <para>P2b 默认开：仅对 `SupportsSubclassHost` 的载体生效（EDIT）；`TRAE_TEXT_INPUT_SUBCLASS=0` 可回退 P1。
/// P3 仍默认关；没有执行端时只记 shadow，不接管像素。</para>
/// </summary>
internal static class TextInputPathSwitches
{
    static TextInputPathSwitches()
    {
        SubclassHostOptIn = ReadFlag("TRAE_TEXT_INPUT_SUBCLASS", defaultValue: true);
        CustomEditorOptIn = ReadFlag("TRAE_TEXT_INPUT_CUSTOM_EDITOR");
        RealBackdropRequired = ReadFlag("TRAE_TEXT_INPUT_REAL_BACKDROP");
    }

    /// <summary>允许 P2b 子类化路径参与裁决（默认开；env=0 回退）。</summary>
    public static bool SubclassHostOptIn { get; set; }

    /// <summary>允许 P3 自绘编辑器路径参与裁决（执行端仍留到 C4）。</summary>
    public static bool CustomEditorOptIn { get; set; }

    /// <summary>要求实时背板（不具备时显式记 `real-backdrop-unreachable`）。</summary>
    public static bool RealBackdropRequired { get; set; }

    /// <summary>当前开关快照（传值，裁决期不读可变静态）。</summary>
    public static TextInputPathOptions Current
        => new(SubclassHostOptIn, CustomEditorOptIn, RealBackdropRequired);

    /// <summary>恢复默认（测试/回滚用）。</summary>
    public static void Reset()
    {
        SubclassHostOptIn = true;
        CustomEditorOptIn = false;
        RealBackdropRequired = false;
    }

    /// <summary>临时 opt-in 入口（接入配置后删除）：1/true 开，0/false 关，缺省取默认。</summary>
    private static bool ReadFlag(string name, bool defaultValue = false)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(value)) return defaultValue;
        return value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>路径开关快照。</summary>
/// <param name="SubclassHostOptIn">是否允许 P2b。</param>
/// <param name="CustomEditorOptIn">是否允许 P3。</param>
/// <param name="RealBackdropRequired">是否要求实时背板。</param>
internal readonly record struct TextInputPathOptions(
    bool SubclassHostOptIn,
    bool CustomEditorOptIn,
    bool RealBackdropRequired)
{
    /// <summary>默认：P2b 开，P3/真背板关。</summary>
    public static readonly TextInputPathOptions Default = new(true, false, false);
}
