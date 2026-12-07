#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.SurfaceEffectivePlan;

namespace Share.Conversation.Rendering.Surface.Selection;

/// <summary>
/// 进程内选择源：profile、density、overrides 作为一份不可变状态原子发布。
/// 旧属性保留为兼容门面；新消费者应一次读取 <see cref="State"/>，禁止分别读取三个属性。
/// </summary>
public sealed class SurfaceSelectionProvider : ISurfaceSelectionSource
{
    /// <summary>缺省档（与声明面 default 档一致）。</summary>
    public const string DefaultProfile = "default";

    public sealed record SelectionState(
        string ProfileId,
        string DensityId,
        IReadOnlyDictionary<string, string> Overrides,
        long Revision);

    private static readonly IReadOnlyDictionary<string, string> EmptyOverrides =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private readonly AtomicSnapshot<SelectionState> _state = new(
        new SelectionState(DefaultProfile, string.Empty, EmptyOverrides, 0));
    private readonly object _replaceGate = new();

    /// <summary>当前选择源（装配期注入/运行期换肤的单一访问点）。</summary>
    public static SurfaceSelectionProvider Current { get; } = new();

    /// <summary>完整选择状态的一次原子读取。</summary>
    public SelectionState State => _state.Current!.Value;

    /// <summary>选择状态代次；与 <see cref="State.Revision"/> 来自同一快照。</summary>
    public long Revision => _state.Current?.Revision ?? 0;

    /// <summary>当前档（空 ⇒ default）。</summary>
    public string ProfileId
    {
        get => State.ProfileId;
        set => Replace(value, State.DensityId, State.Overrides);
    }

    /// <summary>当前密度档（空 ⇒ 皮肤自身声明的密度；只作用于标量类令牌）。</summary>
    public string DensityId
    {
        get => State.DensityId;
        set => Replace(State.ProfileId, value, State.Overrides);
    }

    /// <summary>当前覆盖（只读快照；设置后指纹变化 ⇒ 旧缓存/旧写槽失效）。</summary>
    public IReadOnlyDictionary<string, string> Overrides
    {
        get => State.Overrides;
        set => Replace(State.ProfileId, State.DensityId, value);
    }

    /// <summary>一次替换完整选择，避免多个属性 setter 产生中间代次。</summary>
    public SelectionState Replace(
        string? profileId,
        string? densityId,
        IReadOnlyDictionary<string, string>? overrides)
    {
        lock (_replaceGate)
        {
            var previousRevision = State.Revision;
            var profile = string.IsNullOrWhiteSpace(profileId) ? DefaultProfile : profileId.Trim();
            var density = densityId?.Trim() ?? string.Empty;
            // null 表示保留当前覆盖；显式空字典才是清空。
            var effectiveOverrides = overrides is null
                ? State.Overrides
                : new Dictionary<string, string>(overrides, StringComparer.Ordinal);

            var next = new SelectionState(profile, density, effectiveOverrides, previousRevision + 1);
            var fingerprint = ComputeFingerprint(string.Empty, profile, string.Empty, effectiveOverrides, density);
            _state.Publish(next, fingerprint);
            return next;
        }
    }

    /// <inheritdoc />
    public SurfaceSelection Select(string viewKey, string carrierId)
    {
        var state = State;
        var view = viewKey ?? string.Empty;
        var carrier = carrierId ?? string.Empty;
        return new SurfaceSelection(
            view,
            state.ProfileId,
            carrier,
            state.Overrides,
            ComputeFingerprint(view, state.ProfileId, carrier, state.Overrides, state.DensityId),
            state.DensityId);
    }

    /// <summary>选择指纹（结构事实；同输入必同值，不含 density 的旧重载）。</summary>
    public static string Fingerprint(
        string viewKey,
        string profileId,
        string carrierId,
        IReadOnlyDictionary<string, string>? overrides)
        => ComputeFingerprint(viewKey, profileId, carrierId, overrides, string.Empty);

    /// <summary>完整选择指纹；density 是生效标量令牌的输入，不得漏出缓存键。</summary>
    public static string Fingerprint(
        string viewKey,
        string profileId,
        string carrierId,
        IReadOnlyDictionary<string, string>? overrides,
        string? densityId)
        => ComputeFingerprint(viewKey, profileId, carrierId, overrides, densityId);

    private static string ComputeFingerprint(
        string viewKey,
        string profileId,
        string carrierId,
        IReadOnlyDictionary<string, string>? overrides,
        string? densityId)
    {
        var fields = new List<KeyValuePair<string, string?>>
        {
            new("view", viewKey ?? string.Empty),
            new("profile", profileId ?? string.Empty),
            new("carrier", carrierId ?? string.Empty),
            new("density", densityId ?? string.Empty),
        };

        if (overrides is not null)
        {
            foreach (var pair in overrides)
            {
                fields.Add(new KeyValuePair<string, string?>("override:" + pair.Key, pair.Value));
            }
        }

        return SurfacePlanFingerprint.Compute(fields);
    }
}
