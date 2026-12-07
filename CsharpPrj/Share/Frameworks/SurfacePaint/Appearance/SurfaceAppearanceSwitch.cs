#nullable enable

using System;
using System.Linq;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Selection;
using Share.SurfacePaint.Compat;

namespace Share.SurfacePaint.Appearance;

/// <summary>切档结果分类（回执文案的唯一判据；禁按布尔返回值反推原因）。</summary>
public enum SurfaceApplyStatus
{
    /// <summary>请求档已装配并生效（与切换前不同档）。</summary>
    Applied,

    /// <summary>请求档已按现有设置重装配，但与切换前同档（档位未变）。</summary>
    Unchanged,

    /// <summary>请求为空或启动期已提交档失效 ⇒ 采用声明 <c>active_profile</c>（已落日志）。</summary>
    Defaulted,

    /// <summary>显式/请求档名在声明中不存在（明确失败，未改写现状）。</summary>
    ProfileNotDeclared,

    /// <summary>声明不可用或未提供可用 <c>active_profile</c>。</summary>
    NoDeclaredProfile,

    /// <summary>装配或装配记录校验失败（已回滚）。</summary>
    InstallFailed,

    /// <summary>重应用时尚未装配。</summary>
    NotInstalled,
}

/// <summary>切档结果：状态 + 涉及档名（失败 = 请求档；成功 = 生效档）。</summary>
public readonly record struct SurfaceApplyResult(SurfaceApplyStatus Status, string Profile)
{
    /// <summary>是否已生效（含「同档重装配」与「采用声明缺省」）。</summary>
    public bool Applied => Status is SurfaceApplyStatus.Applied
        or SurfaceApplyStatus.Unchanged
        or SurfaceApplyStatus.Defaulted;
}

/// <summary>
/// 外观档切换（**唯一入口**）：校验声明档存在 → 装配 → 验证 → 提交选择源 → 通知消费方 → 落盘。
/// <para>启动装配与运行期换档走同一条路径；「当前档」只有 <see cref="SurfaceSelectionProvider"/> 一份。</para>
/// <para>原子性：提交前失败 ⇒ 回装旧档并恢复选择源，且**不落盘**；只有用户主动切换且事务成功才写盘。</para>
/// <para>宿主反向依赖：本类不引用任何宿主程序集；载体事实（偏好存储 / 安装目标）只经
/// <see cref="SurfaceAppearancePorts"/> 端口；宿主侧缓存失效由订阅 <see cref="Applied"/> 完成。</para>
/// </summary>
public static class SurfaceAppearanceSwitch
{
    private static readonly object Gate = new();

    /// <summary>最近一次成功装配的声明与载体（换档/重装配的唯一依据；null ⇒ 尚未装配）。</summary>
    private static SurfaceProgramDeclaration? _currentProgram;
    private static string _currentCarrier = string.Empty;

    /// <summary>切档完成（参数 = 生效档）。订阅方负责失效自身缓存并重绑；异常被记录，不回滚切档结果。</summary>
    public static event Action<string>? Applied;

    /// <summary>是否已装配（未装配 ⇒ 切档/重装配明确失败，不假装生效）。</summary>
    public static bool IsInstalled => _currentProgram is { IsDeclared: true };

    /// <summary>
    /// 应用指定档（布尔便捷入口；结果分类见 <see cref="TryApply"/>）。
    /// </summary>
    /// <param name="program">表面声明。</param>
    /// <param name="profileId">目标档（null/空 ⇒ 按来源读持久化档）。</param>
    /// <param name="carrierId">载体 id（**必填**：框架不给载体默认值）。</param>
    /// <param name="persistSelection">是否为用户主动切换（true 才会在成功后写盘）。</param>
    public static bool Apply(
        SurfaceProgramDeclaration program,
        string? profileId,
        string carrierId,
        bool persistSelection = false)
        => TryApply(program, profileId, carrierId, persistSelection).Applied;

    /// <summary>
    /// 应用指定档并返回结果分类（**唯一实现**：返回值与状态栏回执都从这里派生）。
    /// <para>档解析：<paramref name="profileId"/> 非空 ⇒ 用它；为空时，用户主动切换（<paramref name="persistSelection"/>）
    /// 读草稿 <c>surface.values.profile</c>，启动装配读已提交 <c>surface.profile</c>。</para>
    /// <para>显式/请求档名在声明中不存在 ⇒ <see cref="SurfaceApplyStatus.ProfileNotDeclared"/>，不改现状、不替换档名。</para>
    /// <para>请求为空（首次/恢复缺省）或启动期已提交档失效 ⇒ 显式采用声明 <c>active_profile</c>
    /// （<see cref="SurfaceApplyStatus.Defaulted"/>，落日志；启动不因陈旧偏好而不装配）。</para>
    /// </summary>
    /// <param name="program">表面声明。</param>
    /// <param name="profileId">目标档（null/空 ⇒ 按来源读持久化档）。</param>
    /// <param name="carrierId">载体 id（**必填**：框架不给载体默认值）。</param>
    /// <param name="persistSelection">是否为用户主动切换（true 才会在成功后写盘）。</param>
    public static SurfaceApplyResult TryApply(
        SurfaceProgramDeclaration program,
        string? profileId,
        string carrierId,
        bool persistSelection = false)
    {
        if (program is null || !program.IsDeclared)
            return new SurfaceApplyResult(SurfaceApplyStatus.NoDeclaredProfile, string.Empty);

        var preferences = SurfaceAppearancePorts.RequirePreferences();

        var explicitProfile = !string.IsNullOrWhiteSpace(profileId);
        var startup = !explicitProfile && !persistSelection;
        var requested = (explicitProfile
                ? profileId!.Trim()
                : (persistSelection
                    ? preferences.RequestedProfile()
                    : preferences.CommittedProfile())?.Trim())
            ?? string.Empty;

        var defaulted = false;
        string target;

        if (requested.Length > 0 && IsDeclaredProfile(program, requested))
        {
            target = requested;
        }
        else if (startup && requested.Length > 0)
        {
            // 启动恢复使用显式、有限的迁移表；没有等价定义的历史档回退 active 并保留原请求。
            // 用户主动选择不存在的档仍走 ProfileNotDeclared，避免假成功。
            var active = program.ActiveProfile?.Trim() ?? string.Empty;
            if (!IsDeclaredProfile(program, active))
            {
                SurfaceCompatLog.Log("SurfaceAppearanceSwitch_no_declared_profile", new
                {
                    requested,
                    carrier = carrierId,
                    active
                });
                return new SurfaceApplyResult(SurfaceApplyStatus.NoDeclaredProfile, requested);
            }

            var policy = new Modules.Frameworks.SurfaceEffectivePlan.ProfileMigrationPolicy(
                DeclaredProfileNames(program),
                active,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["flat"] = active,
                });
            var migration = policy.Migrate(requested);

            target = migration.ProfileId;
            defaulted = migration.Status != Modules.Frameworks.SurfaceEffectivePlan.ProfileMigrationStatus.Unchanged;
            SurfaceCompatLog.Log(
                migration.Status == Modules.Frameworks.SurfaceEffectivePlan.ProfileMigrationStatus.Migrated
                    ? "SurfaceAppearanceSwitch_profile_migrated"
                    : "SurfaceAppearanceSwitch_committed_profile_defaulted",
                new
                {
                    requested,
                    applied = target,
                    reason = migration.ReasonCode,
                    migration = migration.Status.ToString(),
                    carrier = carrierId
                });
        }
        else if (requested.Length > 0 && !startup)
        {
            // 显式档名 / 用户主动切换：档名不存在即失败；不替换成 active_profile（否则状态栏会假成功）。
            SurfaceCompatLog.Log("SurfaceAppearanceSwitch_profile_not_declared", new
            {
                profile = requested,
                carrier = carrierId,
                source = explicitProfile ? "explicit" : "requested",
                declared = DeclaredProfiles(program)
            });
            return new SurfaceApplyResult(SurfaceApplyStatus.ProfileNotDeclared, requested);
        }
        else
        {
            // 请求为空（首次/恢复缺省）或启动期已提交档在声明中失效：采用声明缺省档，并显式落日志。
            var active = program.ActiveProfile?.Trim() ?? string.Empty;
            if (!IsDeclaredProfile(program, active))
            {
                SurfaceCompatLog.Log("SurfaceAppearanceSwitch_no_declared_profile", new
                {
                    requested,
                    carrier = carrierId,
                    active
                });
                return new SurfaceApplyResult(SurfaceApplyStatus.NoDeclaredProfile, requested);
            }

            if (requested.Length > 0)
            {
                SurfaceCompatLog.Log("SurfaceAppearanceSwitch_committed_profile_defaulted", new
                {
                    committed = requested,
                    applied = active,
                    carrier = carrierId
                });
            }

            target = active;
            defaulted = true;
        }

        var profileChanged = false;
        lock (Gate)
        {
            // 1) snapshot：回滚只依赖这几个值，commit 段之前不许前移。
            //    「当前档」只从选择源读这一次（锁内，唯一读点）：锁外读不受 Gate 保护，会让 Applied/Unchanged 失真。
            var previousProgram = _currentProgram;
            var previousCarrier = _currentCarrier;
            var installedBefore = previousProgram is { IsDeclared: true };
            var previousProfile = installedBefore ? SurfaceSelectionProvider.Current.ProfileId : null;
            profileChanged = !installedBefore
                             || !string.Equals(previousProfile, target, StringComparison.Ordinal);

            // 2) Install（不预先改写选择源，避免失败留下半态）。
            var installed = SkinAppearanceInstaller.Install(program, target, carrierId);

            // 3) 失败回滚；装配记录（SkinDiagnostics）只是只读镜像，不作为「是否已生效」的第二判据。
            if (!installed)
            {
                RollbackLocked(previousProgram, previousProfile, previousCarrier, target, carrierId);
                SurfaceCompatLog.Log("SurfaceAppearanceSwitch_commit_failed", new
                {
                    target,
                    carrier = carrierId,
                    stage = "install",
                    previous = previousProfile
                });
                return new SurfaceApplyResult(SurfaceApplyStatus.InstallFailed, target);
            }

            // 4) commit：选择源（「当前档」的唯一写者）与「已装配声明」一起前移。
            SurfaceSelectionProvider.Current.ProfileId = target;
            _currentProgram = program;
            _currentCarrier = carrierId;
        }

        // 5) 通知消费方失效缓存；异常只记录，不回滚已提交结果。
        RaiseApplied(target);

        // 6) 只有用户主动切换且事务成功才落盘。
        if (persistSelection)
        {
            preferences.CommitSelection(target, program.Fingerprint);
        }

        return new SurfaceApplyResult(
            defaulted
                ? SurfaceApplyStatus.Defaulted
                : (profileChanged ? SurfaceApplyStatus.Applied : SurfaceApplyStatus.Unchanged),
            target);
    }

    /// <summary>按已安装声明 + 持久化草稿档重新应用（画质面板「应用 / 恢复默认」的唯一路径，成功后落盘）。</summary>
    public static SurfaceApplyResult ReapplyRequested()
        => _currentProgram is { } program
            ? TryApply(program, null, _currentCarrier, persistSelection: true)
            : new SurfaceApplyResult(SurfaceApplyStatus.NotInstalled, string.Empty);

    /// <summary>
    /// 档名存在性校验（写入口的唯一判据）：在已装配声明里查 <c>EffectiveProfile</c>；
    /// 未装配 ⇒ 明确失败（无法校验的值不得放行）。
    /// </summary>
    /// <param name="profileId">待写入的档名（非空）。</param>
    /// <param name="receipt">失败原因（成功为空串）。</param>
    public static bool TryValidateProfile(string? profileId, out string receipt)
    {
        var name = profileId?.Trim() ?? string.Empty;
        if (_currentProgram is not { IsDeclared: true } program)
        {
            receipt = "外观尚未安装：无法校验档名";
            return false;
        }

        if (IsDeclaredProfile(program, name))
        {
            receipt = string.Empty;
            return true;
        }

        receipt = $"档名「{name}」不在表面声明中（可用档：{DeclaredProfiles(program)}）";
        return false;
    }

    /// <summary>
    /// 档名存在性（**唯一判据**）：应用、缺省回落、写入校验三处共用。
    /// <para>只看声明的档表（<c>Profiles</c>）；未声明/空名 ⇒ 不存在。不展开 <c>extends</c> 链（那只是取值，不改变存在性）。</para>
    /// </summary>
    /// <param name="program">表面声明。</param>
    /// <param name="profileId">档名（可空/含空白）。</param>
    private static bool IsDeclaredProfile(SurfaceProgramDeclaration program, string profileId)
        => program is { IsDeclared: true }
           && !string.IsNullOrWhiteSpace(profileId)
           && program.Profiles.ContainsKey(profileId);

    /// <summary>声明中可用档名的稳定文本（回执/校验共用；禁各处各拼一份）。</summary>
    public static string DeclaredProfileList
        => _currentProgram is { IsDeclared: true } program ? DeclaredProfiles(program) : string.Empty;

    private static string DeclaredProfiles(SurfaceProgramDeclaration program)
        => string.Join(", ", DeclaredProfileNames(program));

    private static IReadOnlyList<string> DeclaredProfileNames(SurfaceProgramDeclaration program)
        => program.Profiles.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// 启动装配：只用**已提交**档（<c>surface.profile</c>，旧文件兼容 <c>panels.profile</c>），
    /// 缺省回落声明 <c>active_profile</c>；**不写盘**。
    /// </summary>
    /// <param name="program">表面声明。</param>
    /// <param name="carrierId">载体 id（**必填**：框架不给载体默认值）。</param>
    public static bool ApplyCommitted(SurfaceProgramDeclaration program, string carrierId)
        => Apply(program, null, carrierId, persistSelection: false);

    /// <summary>失败回滚：有旧档则回装旧档，否则卸载；选择源恢复到旧值。调用方必须持有 <see cref="Gate"/>。</summary>
    private static void RollbackLocked(
        SurfaceProgramDeclaration? previousProgram,
        string? previousProfile,
        string previousCarrier,
        string target,
        string carrierId)
    {
        var hasPrevious = previousProgram is { IsDeclared: true } && !string.IsNullOrWhiteSpace(previousProfile);
        if (!hasPrevious)
        {
            SkinAppearanceInstaller.Uninstall();
            SurfaceSelectionProvider.Current.ProfileId = SurfaceSelectionProvider.DefaultProfile;
            return;
        }

        var restored = SkinAppearanceInstaller.Install(previousProgram!, previousProfile!, previousCarrier);
        if (restored)
        {
            SurfaceSelectionProvider.Current.ProfileId = previousProfile!;
            return;
        }

        SkinAppearanceInstaller.Uninstall();
        SurfaceSelectionProvider.Current.ProfileId = SurfaceSelectionProvider.DefaultProfile;
        SurfaceCompatLog.Log("SurfaceAppearanceSwitch_rollback_failed", new
        {
            target,
            previous = previousProfile,
            carrier = carrierId,
            error = "install-previous-returned-false"
        });
    }

    private static void RaiseApplied(string profile)
    {
        var handlers = Applied;
        if (handlers is null) return;

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<string>)handler)(profile);
            }
            catch (Exception ex)
            {
                SurfaceCompatLog.Log("SurfaceAppearanceSwitch_consumer_failed", new { profile, message = ex.Message });
            }
        }
    }
}
