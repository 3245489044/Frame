using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>
/// 编辑面会话：持有基线 / 草稿文本 / 草稿选择，并把「解析 → 差量」串成一次提交的输入。
/// <para>会话不是写者：写入必须经 <see cref="EditSurfaceWriter"/>（唯一事务入口）。</para>
/// </summary>
public sealed class EditSurfaceSession
{
    private EditSurfaceDocument _baseline;
    private string _draftText;
    private IReadOnlyDictionary<string, IReadOnlyList<string>> _draftSelections;

    /// <summary>以基线文档开会话（草稿 = 基线）。</summary>
    public EditSurfaceSession(EditSurfaceDocument baseline)
    {
        _baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        _draftText = baseline.Text;
        _draftSelections = baseline.Selections;
    }

    /// <summary>当前基线。</summary>
    public EditSurfaceDocument Baseline => _baseline;

    /// <summary>草稿文本。</summary>
    public string DraftText => _draftText;

    /// <summary>草稿选择。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> DraftSelections => _draftSelections;

    /// <summary>换基线（草稿重置为新基线）。</summary>
    public void Reset(EditSurfaceDocument baseline)
    {
        _baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        _draftText = baseline.Text;
        _draftSelections = baseline.Selections;
    }

    /// <summary>更新草稿（null ⇒ 取当前值，不静默清空）。</summary>
    public void UpdateDraft(string? text, IReadOnlyDictionary<string, IReadOnlyList<string>>? selections)
    {
        if (text is not null) _draftText = text;
        if (selections is not null) _draftSelections = selections;
    }

    /// <summary>解析草稿（对当前基线）。</summary>
    public EditSurfaceParseResult Parse() => EditSurfaceParser.Parse(_draftText, _baseline);

    /// <summary>差量（对当前基线 + 草稿选择）。</summary>
    public EditSurfacePlan Diff(EditSurfaceParseResult parsed)
        => EditSurfaceDiffer.Diff(_baseline, parsed, _draftSelections);

    /// <summary>校验（含提交摘要）；provider 查询可选。</summary>
    public IReadOnlyList<EditFault> Validate(
        EditSurfaceParseResult parsed,
        string? baseDigest,
        Func<string, string, string, TextSelectionSnapshot?>? options = null)
        => EditSurfaceValidator.Validate(new EditSurfaceValidationRequest(
            _baseline, parsed, _draftSelections, baseDigest, options));
}
