#nullable enable

using System;
using System.Linq;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.Abstractions;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Kernel;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Selection;
using Share.SurfacePaint.Compat;

namespace FrontEndDriven.WinForms.Paint.Appearance;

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
/// <para>宿主反向依赖：本类不引用任何宿主程序集；宿主侧缓存失效由订阅 <see cref="Applied"/> 完成。</para>
/// </summary>
public static class SurfaceAppearanceSwitch
{
    private static readonly object Gate = new();

    /// <summary>最近一次成功装配的声明与载体（换档/重装配的唯一依据；null ⇒ 尚未装配）。</summary>
    private static SurfaceProgramDeclaration? _currentProgram;
    private static string _currentCarrier = "winforms";

    /// <summary>切档完成（参数 = 生效档）。订阅方负责失效自身缓存并重绑；异常被记录，不回滚切档结果。</summary>
    public static event Action<string>? Applied;

    /// <summary>是否已装配（未装配 ⇒ 切档/重装配明确失败，不假装生效）。</summary>
    public static bool IsInstalled => _currentProgram is { IsDeclared: true };

    /// <summary>
    /// 应用指定档（布尔便捷入口；结果分类见 <see cref="TryApply"/>）。
    /// </summary>
    /// <param name="program">表面声明。</param>
    /// <param name="profileId">目标档（null/空 ⇒ 按来源读持久化档）。</param>
    /// <param name="carrierId">载体 id。</param>
    /// <param name="persistSelection">是否为用户主动切换（true 才会在成功后写盘）。</param>
    public static bool Apply(
        SurfaceProgramDeclaration program,
        string? profileId = null,
        string carrierId = "winforms",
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
    /// <param name="carrierId">载体 id。</param>
    /// <param name="persistSelection">是否为用户主动切换（true 才会在成功后写盘）。</param>
    public static SurfaceApplyResult TryApply(
        SurfaceProgramDeclaration program,
        string? profileId = null,
        string carrierId = "winforms",
        bool persistSelection = false)
    {
        if (program is null || !program.IsDeclared)
            return new SurfaceApplyResult(SurfaceApplyStatus.NoDeclaredProfile, string.Empty);

        var explicitProfile = !string.IsNullOrWhiteSpace(profileId);
        var startup = !explicitProfile && !persistSelection;
        var requested = (explicitProfile
                ? profileId!.Trim()
                : (persistSelection
                    ? SurfaceQualitySettings.RequestedProfile()
                    : SurfaceQualitySettings.CommittedProfile())?.Trim())
            ?? string.Empty;

        var view = SurfaceProgram.From(program);
        var defaulted = false;
        string target;

        if (requested.Length > 0 && view.EffectiveProfile(requested) is not null)
        {
            target = requested;
        }
        else if (requested.Length > 0 && !startup)
        {
            // 显式档名 / 用户主动切换：档名不存在即失败；不替换成 active_profile（否则状态栏会假成功）。
            FrontEndDrivenLog.Log("SurfaceAppearanceSwitch_profile_not_declared", new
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
            if (active.Length == 0 || view.EffectiveProfile(active) is null)
            {
                FrontEndDrivenLog.Log("SurfaceAppearanceSwitch_no_declared_profile", new
                {
                    requested,
                    carrier = carrierId,
                    active
                });
                return new SurfaceApplyResult(SurfaceApplyStatus.NoDeclaredProfile, requested);
            }

            if (requested.Length > 0)
            {
                FrontEndDrivenLog.Log("SurfaceAppearanceSwitch_committed_profile_defaulted", new
                {
                    committed = requested,
                    applied = active,
                    carrier = carrierId
                });
            }

            target = active;
            defaulted = true;
        }

        var profileChanged = _currentProgram is not { IsDeclared: true }
                             || !string.Equals(SurfaceSelectionProvider.Current.ProfileId, target, StringComparison.Ordinal);

        lock (Gate)
        {
            // 1) snapshot：回滚只依赖这几个值，commit 段之前不许前移。
            var previousProgram = _currentProgram;
            var previousCarrier = _currentCarrier;
            var previousProfile = _currentProgram is { IsDeclared: true }
                ? SurfaceSelectionProvider.Current.ProfileId
                : null;

            // 2) Install（不预先改写选择源，避免失败留下半态）。
            var installed = SkinAppearanceInstaller.Install(program, target, carrierId);

            // 3) 验证：安装返回值 + 装配记录必须同时指向目标档。
            var verified = installed
                && string.Equals(SkinDiagnostics.Current.Profile, target, StringComparison.Ordinal);
            if (!verified)
            {
                RollbackLocked(previousProgram, previousProfile, previousCarrier, target, carrierId);
                FrontEndDrivenLog.Log("SurfaceAppearanceSwitch_commit_failed", new
                {
                    target,
                    carrier = carrierId,
                    stage = installed ? "verify" : "install",
                    previous = previousProfile
                });
                return new SurfaceApplyResult(SurfaceApplyStatus.InstallFailed, target);
            }

            // 4) commit：选择源与「已装配声明」一起前移。
            SurfaceSelectionProvider.Current.ProfileId = target;
            _currentProgram = program;
            _currentCarrier = carrierId;
        }

        // 5) 通知消费方失效缓存；异常只记录，不回滚已提交结果。
        RaiseApplied(target);

        // 6) 只有用户主动切换且事务成功才落盘。
        if (persistSelection)
        {
            var store = AppServiceProvider.Resolve<IUiLayoutStateStore>();
            store?.SetSurfaceSelection(target, program.Fingerprint);
            store?.Flush();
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

        if (name.Length > 0 && SurfaceProgram.From(program).EffectiveProfile(name) is not null)
        {
            receipt = string.Empty;
            return true;
        }

        receipt = $"档名「{name}」不在表面声明中（可用档：{DeclaredProfiles(program)}）";
        return false;
    }

    /// <summary>声明中可用档名的稳定文本（回执/校验共用；禁各处各拼一份）。</summary>
    public static string DeclaredProfileList
        => _currentProgram is { IsDeclared: true } program ? DeclaredProfiles(program) : string.Empty;

    private static string DeclaredProfiles(SurfaceProgramDeclaration program)
        => string.Join(", ", program.Profiles.Keys.OrderBy(key => key, StringComparer.Ordinal));

    /// <summary>
    /// 启动装配：只用**已提交**档（<c>surface.profile</c>，旧文件兼容 <c>panels.profile</c>），
    /// 缺省回落声明 <c>active_profile</c>；**不写盘**。
    /// </summary>
    public static bool ApplyCommitted(
        SurfaceProgramDeclaration program,
        string carrierId = "winforms")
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
        FrontEndDrivenLog.Log("SurfaceAppearanceSwitch_rollback_failed", new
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
                FrontEndDrivenLog.Log("SurfaceAppearanceSwitch_consumer_failed", new { profile, message = ex.Message });
            }
        }
    }
}
