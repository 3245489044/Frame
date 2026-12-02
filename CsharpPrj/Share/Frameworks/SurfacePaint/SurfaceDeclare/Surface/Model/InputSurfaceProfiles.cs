#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;

namespace SurfaceMaterial.Framework;

/// <summary>输入面部件类别（只有 Face 参与面/玻璃裁决；Content/Chrome 不写面像素）。</summary>
public enum InputPartKind
{
    Face = 0,
    Content = 1,
    Chrome = 2,
}

/// <summary>载体无关的写出口类（具体 UiWriteOutlet 由载体能力投影）。</summary>
public enum SurfaceOutletClass
{
    Face = 0,
    HostUnderlay = 1,
    Platform = 2,
    Inherited = 3,
}

/// <summary>内容编辑模式（Declared = 由 control binding 的 Editable 决定）。</summary>
public enum ContentEditMode
{
    Never = 0,
    Always = 1,
    Declared = 2,
}

/// <summary>
/// 输入面部件绑定（L1）：同一 <c>(Participation, Outlet, Content)</c> 契约覆盖按钮、文本与选择面。
/// <para>face 行是既有 <see cref="SurfaceBinding"/> 的规范化投影；其余行是 Content/Chrome 部件。</para>
/// </summary>
public sealed record InputSurfacePartBinding(
    string ComponentId,
    string Part,
    InputPartKind Kind,
    SurfaceParticipation Participation,
    SurfaceOutletClass Outlet,
    SurfaceContentKind Content,
    ContentEditMode Editable,
    bool EditableOnly,
    SurfaceFallbackStep? MinimumStep)
{
    /// <summary>是否 face 部件（唯一进入 alpha/step/玻璃放行的部件）。</summary>
    public bool IsFace => Kind == InputPartKind.Face;

    /// <summary>是否可编辑内容（仅 Content 部件有意义）。</summary>
    public bool IsEditable => Kind == InputPartKind.Content
        && Content == SurfaceContentKind.Text
        && Editable != ContentEditMode.Never;
}

/// <summary>语义 profile（不按控件类型命名；控件类型只经 control binding 映射到本类）。</summary>
public sealed record InputSurfaceProfile(
    string ComponentId,
    string MaterialId,
    string Slot,
    SurfaceFallbackPolicy FallbackPolicy,
    SurfaceFallbackStep MinimumStep,
    IReadOnlyList<InputSurfacePartBinding> Parts)
{
    /// <summary>按部件名取绑定（未登记 ⇒ null）。</summary>
    public InputSurfacePartBinding? Part(string? part)
    {
        if (string.IsNullOrWhiteSpace(part)) return null;
        foreach (var binding in Parts)
        {
            if (string.Equals(binding.Part, part, StringComparison.OrdinalIgnoreCase))
                return binding;
        }
        return null;
    }

    /// <summary>face 部件（每个 profile 恰一条）。</summary>
    public InputSurfacePartBinding Face => Parts.Single(part => part.Kind == InputPartKind.Face);
}

/// <summary>控件类型 → 语义 profile 的绑定结果（唯一允许出现控件类型名的数据层）。</summary>
public sealed record InputSurfaceControlBinding(
    string ControlType,
    string ProfileId,
    bool Editable,
    bool IsSupported,
    string Reason);

/// <summary>
/// 5 个语义 profile 的唯一声明表。
/// <para>共 27 个部件行：button=2、single=5、multiline=6、rich=6、choice=8。</para>
/// </summary>
public static class InputSurfaceProfiles
{
    public const string ActionButton = "action.button";
    public const string TextSingle = "field.text.single";
    public const string TextMultiline = "field.text.multiline";
    public const string TextRich = "field.text.rich";
    public const string Choice = "field.choice";

    private static readonly IReadOnlyDictionary<string, InputSurfaceProfile> Profiles =
        new Dictionary<string, InputSurfaceProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [ActionButton] = Profile(
                ActionButton, SurfaceSlotNames.ControlSurface,
                Part(ActionButton, "face", InputPartKind.Face, SurfaceParticipation.Owned,
                    SurfaceOutletClass.Face, SurfaceContentKind.None, ContentEditMode.Never, false,
                    SurfaceFallbackStep.L2SolidFace),
                Part(ActionButton, "label", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Glyph)),

            [TextSingle] = Profile(
                TextSingle, SurfaceSlotNames.ControlFace,
                Part(TextSingle, "face", InputPartKind.Face, SurfaceParticipation.Borrowed,
                    SurfaceOutletClass.HostUnderlay, SurfaceContentKind.None, ContentEditMode.Never, false,
                    SurfaceFallbackStep.L2SolidFace),
                Part(TextSingle, "value", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Text, ContentEditMode.Always),
                Part(TextSingle, "placeholder", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Text),
                Part(TextSingle, "caret", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None),
                Part(TextSingle, "selection", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None)),

            [TextMultiline] = Profile(
                TextMultiline, SurfaceSlotNames.ControlFace,
                Part(TextMultiline, "face", InputPartKind.Face, SurfaceParticipation.Borrowed,
                    SurfaceOutletClass.HostUnderlay, SurfaceContentKind.None, ContentEditMode.Never, false,
                    SurfaceFallbackStep.L2SolidFace),
                Part(TextMultiline, "value", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Text, ContentEditMode.Always),
                Part(TextMultiline, "placeholder", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Text),
                Part(TextMultiline, "caret", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None),
                Part(TextMultiline, "selection", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None),
                Part(TextMultiline, "scroll", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None)),

            [TextRich] = Profile(
                TextRich, SurfaceSlotNames.ControlFace,
                Part(TextRich, "face", InputPartKind.Face, SurfaceParticipation.Owned,
                    SurfaceOutletClass.Face, SurfaceContentKind.None, ContentEditMode.Never, false,
                    SurfaceFallbackStep.L2SolidFace),
                Part(TextRich, "value", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Text, ContentEditMode.Always),
                Part(TextRich, "placeholder", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Text),
                Part(TextRich, "caret", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None),
                Part(TextRich, "selection", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None),
                Part(TextRich, "scroll", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None)),

            [Choice] = Profile(
                Choice, SurfaceSlotNames.ControlFace,
                Part(Choice, "face", InputPartKind.Face, SurfaceParticipation.Borrowed,
                    SurfaceOutletClass.HostUnderlay, SurfaceContentKind.None, ContentEditMode.Never, false,
                    SurfaceFallbackStep.L2SolidFace),
                Part(Choice, "value", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Text, ContentEditMode.Declared),
                Part(Choice, "placeholder", InputPartKind.Content, SurfaceParticipation.Inherited,
                    SurfaceOutletClass.Inherited, SurfaceContentKind.Text, ContentEditMode.Never, true),
                Part(Choice, "caret", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None, ContentEditMode.Never, true),
                Part(Choice, "selection", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None, ContentEditMode.Never, true),
                Part(Choice, "popup", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None),
                Part(Choice, "items", InputPartKind.Content, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.Items),
                Part(Choice, "popupScroll", InputPartKind.Chrome, SurfaceParticipation.Platform,
                    SurfaceOutletClass.Platform, SurfaceContentKind.None)),
        };

    /// <summary>全部 profile（5 个）。</summary>
    public static IReadOnlyCollection<InputSurfaceProfile> All => Profiles.Values.ToArray();

    /// <summary>全部部件行（27 行）。</summary>
    public static int PartCount => Profiles.Values.Sum(profile => profile.Parts.Count);

    /// <summary>按语义 id 取 profile（未登记 ⇒ null）。</summary>
    public static InputSurfaceProfile? Profile(string? componentId)
        => componentId is not null && Profiles.TryGetValue(componentId, out var profile) ? profile : null;

    /// <summary>
    /// 契约自检（不依赖渲染）：用于装配期/单测确认 5 profile、27 部件、各部件结构合法。
    /// </summary>
    public static IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();
        if (Profiles.Count != 5) issues.Add($"profile-count:{Profiles.Count}!=5");
        if (PartCount != 27) issues.Add($"part-count:{PartCount}!=27");

        foreach (var profile in Profiles.Values)
        {
            if (profile.Parts.Count == 0) issues.Add("profile-empty:" + profile.ComponentId);
            if (profile.Parts.Count(part => part.Kind == InputPartKind.Face) != 1)
                issues.Add("face-count:" + profile.ComponentId);

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in profile.Parts)
            {
                if (!names.Add(part.Part)) issues.Add("part-duplicate:" + profile.ComponentId + ":" + part.Part);
                if (!string.Equals(part.ComponentId, profile.ComponentId, StringComparison.OrdinalIgnoreCase))
                    issues.Add("component-mismatch:" + profile.ComponentId + ":" + part.Part);

                switch (part.Kind)
                {
                    case InputPartKind.Face:
                        if (part.Content != SurfaceContentKind.None)
                            issues.Add("face-content:" + profile.ComponentId + ":" + part.Part);
                        if (part.MinimumStep is null)
                            issues.Add("face-min-missing:" + profile.ComponentId + ":" + part.Part);
                        if (part.Participation is SurfaceParticipation.Inherited or SurfaceParticipation.Platform)
                            issues.Add("face-participation:" + profile.ComponentId + ":" + part.Part);
                        if (part.Outlet is SurfaceOutletClass.Inherited or SurfaceOutletClass.Platform)
                            issues.Add("face-outlet:" + profile.ComponentId + ":" + part.Part);
                        break;

                    case InputPartKind.Content:
                        if (part.Content == SurfaceContentKind.None)
                            issues.Add("content-empty:" + profile.ComponentId + ":" + part.Part);
                        if (part.Participation is not (SurfaceParticipation.Inherited or SurfaceParticipation.Platform))
                            issues.Add("content-participation:" + profile.ComponentId + ":" + part.Part);
                        if (part.Outlet is not (SurfaceOutletClass.Inherited or SurfaceOutletClass.Platform))
                            issues.Add("content-outlet:" + profile.ComponentId + ":" + part.Part);
                        if (part.MinimumStep is not null)
                            issues.Add("content-min:" + profile.ComponentId + ":" + part.Part);
                        break;

                    case InputPartKind.Chrome:
                        if (part.Content != SurfaceContentKind.None)
                            issues.Add("chrome-content:" + profile.ComponentId + ":" + part.Part);
                        if (part.Participation != SurfaceParticipation.Platform)
                            issues.Add("chrome-participation:" + profile.ComponentId + ":" + part.Part);
                        if (part.Outlet != SurfaceOutletClass.Platform)
                            issues.Add("chrome-outlet:" + profile.ComponentId + ":" + part.Part);
                        if (part.MinimumStep is not null)
                            issues.Add("chrome-min:" + profile.ComponentId + ":" + part.Part);
                        break;
                }

                if (part.EditableOnly && !string.Equals(profile.ComponentId, Choice, StringComparison.OrdinalIgnoreCase))
                    issues.Add("editable-only-outside-choice:" + profile.ComponentId + ":" + part.Part);
            }
        }

        return issues;
    }

    private static InputSurfaceProfile Profile(string componentId, string slot, params InputSurfacePartBinding[] parts)
        => new(
            componentId,
            slot,
            slot,
            SurfaceFallbackPolicy.RequireGlassFace,
            SurfaceFallbackStep.L2SolidFace,
            Array.AsReadOnly(parts));

    private static InputSurfacePartBinding Part(
        string componentId,
        string part,
        InputPartKind kind,
        SurfaceParticipation participation,
        SurfaceOutletClass outlet,
        SurfaceContentKind content,
        ContentEditMode editable = ContentEditMode.Never,
        bool editableOnly = false,
        SurfaceFallbackStep? minimumStep = null)
        => new(componentId, part, kind, participation, outlet, content, editable, editableOnly, minimumStep);
}

/// <summary>
/// 控件类型 → 语义 profile 的唯一数据映射。
/// <para>本类只做查找，不读控件实例、不决定材质/alpha/step/写者；未知类型显式 Unsupported。</para>
/// </summary>
public static class InputSurfaceControlMap
{
    /// <summary>解析控件类型；<paramref name="multiline"/> 仅对 textbox 有意义。</summary>
    public static InputSurfaceControlBinding Resolve(
        string? controlType, bool multiline = false, bool? editable = null)
    {
        var key = (controlType ?? string.Empty).Trim().ToLowerInvariant();
        return key switch
        {
            "textbox" => Supported(key, multiline ? InputSurfaceProfiles.TextMultiline : InputSurfaceProfiles.TextSingle, true, "control:textbox"),
            "maskedtextbox" => Supported(key, InputSurfaceProfiles.TextSingle, true, "control:maskedtextbox"),
            "richtextbox" => Supported(key, InputSurfaceProfiles.TextRich, true, "control:richtextbox"),
            "input" => Supported(key, InputSurfaceProfiles.TextSingle, true, "control:input"),
            "textarea" => Supported(key, InputSurfaceProfiles.TextMultiline, true, "control:textarea"),
            "contenteditable" => Supported(key, InputSurfaceProfiles.TextRich, true, "control:contenteditable"),
            "combobox" => Supported(key, InputSurfaceProfiles.Choice, editable ?? true, "control:combobox"),
            "select" => Supported(key, InputSurfaceProfiles.Choice, editable ?? false, "control:select"),
            "button" or "checkbox" or "radiobutton" or "radio" =>
                Supported(key, InputSurfaceProfiles.ActionButton, false, "control:" + key),
            _ => new InputSurfaceControlBinding(key, string.Empty, false, false,
                "unsupported-control-type:" + key),
        };
    }

    private static InputSurfaceControlBinding Supported(
        string controlType, string profileId, bool editable, string reason)
        => new(controlType, profileId, editable, true, reason);
}
