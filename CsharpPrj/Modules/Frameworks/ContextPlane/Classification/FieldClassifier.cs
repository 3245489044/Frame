namespace Modules.Frameworks.ContextPlane;

/// <summary>
/// 字段级分类器：按声明序首命中；未命中 ⇒ <see cref="DataClasses.ToolRaw"/> 且不可进提示词（deny-by-default）。
/// </summary>
public sealed class FieldClassifier
{
    private readonly DataClassManifest _manifest;

    public FieldClassifier(DataClassManifest manifest)
        => _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));

    public DataClassManifest Manifest => _manifest;

    public DataClassMatch Classify(string fieldKey)
    {
        if (string.IsNullOrWhiteSpace(fieldKey))
        {
            return new DataClassMatch(string.Empty, _manifest.DefaultClass, PromptEligible: false, MatchedPattern: null);
        }

        foreach (var rule in _manifest.Rules)
        {
            if (Wildcard.Match(rule.Pattern, fieldKey))
            {
                return new DataClassMatch(fieldKey, rule.Class, rule.PromptEligible, rule.Pattern);
            }
        }

        return new DataClassMatch(fieldKey, _manifest.DefaultClass, PromptEligible: false, MatchedPattern: null);
    }

    public bool IsPromptEligible(string fieldKey) => Classify(fieldKey).PromptEligible;

    /// <summary>提示词准入判据：不可进 ⇒ 返回拒绝码（空串 = 通过）。</summary>
    public string CheckPromptEligible(string fieldKey)
        => IsPromptEligible(fieldKey) ? string.Empty : "prompt-field-not-classified:" + fieldKey;
}
