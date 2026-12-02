namespace Modules.Canon;

/// <summary>
/// 实体身份：<c>(LevelId, Kind, Key)</c> 三元组唯一；别名只做映射，不改变身份。
/// <para>身份与位置解耦：键不承载文件/块/坐标，位置只在 <see cref="BindingLocation"/> 出现。</para>
/// </summary>
public readonly record struct EntityId
{
    /// <summary>构造并校验（任一字段为空 ⇒ 抛，禁空身份）。</summary>
    public EntityId(string levelId, string kind, string key)
    {
        LevelId = Require(levelId, nameof(levelId));
        Kind = Require(kind, nameof(kind));
        Key = Require(key, nameof(key));
    }

    /// <summary>层 Id（不透明令牌）。</summary>
    public string LevelId { get; }

    /// <summary>实体类型（不透明令牌；必须已在声明面登记）。</summary>
    public string Kind { get; }

    /// <summary>层内唯一键。</summary>
    public string Key { get; }

    /// <summary>是否已构造出有效身份（默认值 ⇒ false）。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(LevelId) || string.IsNullOrEmpty(Kind) || string.IsNullOrEmpty(Key);

    /// <inheritdoc />
    public override string ToString() => LevelId + "/" + Kind + "#" + Key;

    private static string Require(string? value, string field)
        => string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("实体身份字段不可为空：" + field, field)
            : value.Trim();
}

/// <summary>实体类型键（层内分类的唯一键）：<c>(LevelId, Kind)</c>。</summary>
public readonly record struct EntityTypeKey(string LevelId, string Kind)
{
    /// <inheritdoc />
    public override string ToString() => LevelId + "/" + Kind;
}
