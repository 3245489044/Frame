using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.SurfaceEffectivePlan;

public enum ProfileMigrationStatus
{
    Unchanged,
    Migrated,
    UnknownDefault,
}

/// <summary>选择迁移结果；未知档保留原始请求，便于诊断，不伪装成有效档。</summary>
public sealed record ProfileMigrationResult(
    ProfileMigrationStatus Status,
    string? RequestedProfile,
    string ProfileId,
    string ReasonCode)
{
    public bool IsRecognized => Status is ProfileMigrationStatus.Unchanged or ProfileMigrationStatus.Migrated;
}

/// <summary>
/// 纯 profile 选择策略：有效档保持不变；只有显式迁移表才改变名称；
/// 未知档回退默认并返回稳定原因码。不读取文件、环境或产品默认值。
/// </summary>
public sealed class ProfileMigrationPolicy
{
    private readonly HashSet<string> _validProfiles;
    private readonly IReadOnlyDictionary<string, string> _migrations;

    public ProfileMigrationPolicy(
        IEnumerable<string> validProfiles,
        string defaultProfile,
        IReadOnlyDictionary<string, string>? migrations = null)
    {
        ArgumentNullException.ThrowIfNull(validProfiles);

        _validProfiles = new HashSet<string>(
            validProfiles.Where(static p => !string.IsNullOrWhiteSpace(p)).Select(static p => p.Trim()),
            StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(defaultProfile) || !_validProfiles.Contains(defaultProfile.Trim()))
        {
            throw new ArgumentException("默认档必须属于有效档集合。", nameof(defaultProfile));
        }

        DefaultProfile = defaultProfile.Trim();
        _migrations = migrations is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(migrations, StringComparer.Ordinal);

        foreach (var (source, target) in _migrations)
        {
            if (string.IsNullOrWhiteSpace(source) || !_validProfiles.Contains(target))
            {
                throw new ArgumentException($"迁移项 {source} -> {target} 的目标不是有效档。", nameof(migrations));
            }
        }
    }

    public string DefaultProfile { get; }

    public ProfileMigrationResult Migrate(string? requestedProfile)
    {
        if (string.IsNullOrWhiteSpace(requestedProfile))
        {
            return new(ProfileMigrationStatus.UnknownDefault, requestedProfile, DefaultProfile, "profile-missing");
        }

        var requested = requestedProfile.Trim();
        if (_validProfiles.Contains(requested))
        {
            return new(ProfileMigrationStatus.Unchanged, requested, requested, "profile-valid");
        }

        if (_migrations.TryGetValue(requested, out var migrated))
        {
            return new(ProfileMigrationStatus.Migrated, requested, migrated, "profile-migrated");
        }

        return new(ProfileMigrationStatus.UnknownDefault, requested, DefaultProfile, "profile-unknown");
    }
}
