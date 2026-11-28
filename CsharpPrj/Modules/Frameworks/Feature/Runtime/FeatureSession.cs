using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>
/// 功能会话：持有基线 / 草稿文本 / 草稿选择，并把「解析 → 差量 → 校验」串成一次提交的输入。
/// <para>会话不是写者：写入必须经 <see cref="FeatureWriter"/>（唯一事务入口）。</para>
/// </summary>
public sealed class FeatureSession
{
    private FeatureDocument _baseline;
    private string _draftText;
    private IReadOnlyDictionary<string, IReadOnlyList<string>> _draftSelections;

    /// <summary>以基线文档开会话（草稿 = 基线）。</summary>
    public FeatureSession(FeatureDocument baseline)
    {
        _baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        _draftText = baseline.Text;
        _draftSelections = baseline.Selections;
    }

    /// <summary>当前基线。</summary>
    public FeatureDocument Baseline => _baseline;

    /// <summary>草稿文本。</summary>
    public string DraftText => _draftText;

    /// <summary>草稿选择。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> DraftSelections => _draftSelections;

    /// <summary>换基线（草稿重置为新基线）。</summary>
    public void Reset(FeatureDocument baseline)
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

    /// <summary>解析草稿（对当前基线）：整篇头走整篇、补丁头走补丁（同一 parser 的两种模式）。</summary>
    public FeatureParseResult Parse() => FeatureParser.ParseAuto(_draftText, _baseline);

    /// <summary>差量（对当前基线 + 草稿选择）。</summary>
    public FeaturePlan Diff(FeatureParseResult parsed)
        => FeatureDiffer.Diff(_baseline, parsed, _draftSelections);

    /// <summary>校验（含提交摘要）；provider 查询可选。</summary>
    public IReadOnlyList<FeatureFault> Validate(
        FeatureParseResult parsed,
        string? baseDigest,
        Func<SelectionQuery, SelectionSnapshot?>? options = null)
        => FeatureValidator.Validate(new FeatureValidationRequest(
            _baseline, parsed, _draftSelections, baseDigest, options));
}
