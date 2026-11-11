#nullable enable

using System;
using System.Collections.Generic;

namespace FrontEndDriven.Validation;

/// <summary>尺寸能力状态：区分「原生就执行」「布局内核已适配」「无人适配（声明会被静默忽略）」。</summary>
public enum SizeAdaptation
{
    /// <summary>原生执行声明尺寸，无需适配。</summary>
    None = 0,

    /// <summary>原生不执行，但布局内核 <c>PropertyApplier.ApplyBounds</c> 已适配后执行。</summary>
    LayoutKernelAutoSizeOff = 1,

    /// <summary>原生不执行，当前无适配（声明值被静默忽略，只能靠声明期校验暴露）。</summary>
    Unhandled = 2
}

/// <summary>某控件类型对声明 Width/Height 的原生执行能力。</summary>
public readonly record struct ControlSizeRule(
    bool HonorsWidth,
    bool HonorsHeight,
    SizeAdaptation Adaptation,
    string Reason);

/// <summary>
/// 控件尺寸能力表（单一权威）：WinForms 原生「声明了也不执行」的尺寸属性清单。
/// 布局写入内核（<c>PropertyApplier.ApplyBounds</c>）与声明期校验
/// （<see cref="Validators.ControlSizeCapabilityValidator"/>）共用本表，避免「适配名单」与「校验名单」各自维护而漂移。
/// 数据来源：取证文档 §4.4「同类静默忽略声明尺寸清单」。
/// </summary>
public static class ControlSizeCapability
{
    private const string AutoSizeHeightReason = "AutoSize=true 会把高度回缩为字体行高";

    private static readonly ControlSizeRule Honored = new(true, true, SizeAdaptation.None, string.Empty);

    private static readonly Dictionary<string, ControlSizeRule> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        // ── TextBoxBase：像素路径与比例路径现在共用内核适配（AutoSize=false） ──
        ["textbox"] = new(true, false, SizeAdaptation.LayoutKernelAutoSizeOff, AutoSizeHeightReason),
        ["richtextbox"] = new(true, false, SizeAdaptation.LayoutKernelAutoSizeOff, AutoSizeHeightReason),
        ["maskedtextbox"] = new(true, false, SizeAdaptation.LayoutKernelAutoSizeOff, AutoSizeHeightReason),

        // ── AutoSize=true：宽高都由内容决定，当前无适配 ──
        ["label"] = new(false, false, SizeAdaptation.Unhandled, "AutoSize=true 时宽高由文本决定"),
        ["linklabel"] = new(false, false, SizeAdaptation.Unhandled, "AutoSize=true 时宽高由文本决定"),
        ["checkbox"] = new(false, false, SizeAdaptation.Unhandled, "AutoSize=true 时尺寸由文本与选框字形决定"),
        ["radiobutton"] = new(false, false, SizeAdaptation.Unhandled, "AutoSize=true 时尺寸由文本与选框字形决定"),

        // ── 固定高度控件：高度由字体/主题决定，当前无适配 ──
        ["combobox"] = new(true, false, SizeAdaptation.Unhandled, "高度由字体固定（除 DrawMode=OwnerDrawVariable）"),
        ["numericupdown"] = new(true, false, SizeAdaptation.Unhandled, "复合控件按字体固定高"),
        ["domainupdown"] = new(true, false, SizeAdaptation.Unhandled, "复合控件按字体固定高"),
        ["datetimepicker"] = new(true, false, SizeAdaptation.Unhandled, "复合控件按字体固定高"),
        ["progressbar"] = new(true, false, SizeAdaptation.Unhandled, "系统主题限制固定高"),
        ["trackbar"] = new(true, false, SizeAdaptation.Unhandled, "系统主题限制固定高"),
        ["splitter"] = new(false, false, SizeAdaptation.Unhandled, "厚度方向由 SplitterWidth 决定"),
        ["menustrip"] = new(true, false, SizeAdaptation.Unhandled, "高度由条目字体决定"),
        ["toolstrip"] = new(true, false, SizeAdaptation.Unhandled, "高度由条目字体决定"),
        ["statusstrip"] = new(true, false, SizeAdaptation.Unhandled, "高度由条目字体决定"),
        ["contextmenustrip"] = new(true, false, SizeAdaptation.Unhandled, "高度由条目字体决定"),
    };

    /// <summary>解析控件类型的尺寸能力；未登记类型 = 尊重显式尺寸。</summary>
    public static ControlSizeRule Resolve(string? controlType, bool multiline = false)
    {
        if (string.IsNullOrWhiteSpace(controlType))
            return Honored;

        // 多行 TextBoxBase 的尺寸由布局驱动（高度不再被单行语义回缩）。
        if (multiline && IsTextBoxBase(controlType))
            return Honored;

        return Table.TryGetValue(controlType, out var rule) ? rule : Honored;
    }

    private static bool IsTextBoxBase(string controlType)
        => controlType.Equals("textbox", StringComparison.OrdinalIgnoreCase)
           || controlType.Equals("richtextbox", StringComparison.OrdinalIgnoreCase)
           || controlType.Equals("maskedtextbox", StringComparison.OrdinalIgnoreCase);
}
