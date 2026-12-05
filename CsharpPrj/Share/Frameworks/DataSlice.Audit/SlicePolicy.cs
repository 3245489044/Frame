namespace Share.DataSlice.Audit;

/// <summary>表角色（闭集，不含业务名）：真相 / 事件证据 / 派生投影 / 缓存。</summary>
public enum SliceTableRole
{
    Truth = 0,
    Event = 1,
    Projection = 2,
    Cache = 3,
}

/// <summary>表策略（结构性角色 + append-only / 排除进度 / 责任方标识）。</summary>
public sealed record SlicePolicy(
    string Table,
    SliceTableRole Role,
    bool AppendOnly = false,
    bool ExcludedFromProgress = false,
    string? Owner = null)
{
    /// <summary>未登记表的缺省策略（角色 Truth、不参与进度）；声明面必须显式给出。</summary>
    public static SlicePolicy Default { get; } = new("*", SliceTableRole.Truth, ExcludedFromProgress: true);
}
