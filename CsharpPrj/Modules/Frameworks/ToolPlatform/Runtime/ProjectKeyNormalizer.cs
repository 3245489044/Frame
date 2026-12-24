namespace Modules.Frameworks.ToolPlatform;

/// <summary>项目键规范化单源：文件身份与索引键共用，禁止各自 Trim/ToLower 分叉。</summary>
public static class ProjectKeyNormalizer
{
    public const string DefaultProjectKey = "main";

    public static string Normalize(string? raw)
        => string.IsNullOrWhiteSpace(raw) ? DefaultProjectKey : raw!.Trim().ToLowerInvariant();
}
