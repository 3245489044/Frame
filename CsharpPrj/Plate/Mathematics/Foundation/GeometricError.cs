namespace MathematicalAlgorithms.Foundation;

/// <summary>
/// 几何误差与 LOD 数学（纯函数）：体素基尺寸 <c>C0 = chunkSizeCm</c>，第 k 级格边长 <c>C_k = C0·2^k</c>，
/// 几何误差（半格）<c>e_k = C_k/2</c>。
/// <para>屏幕空间误差：<c>ε_px(k,d) = e_k·H / (2·tan(fov/2)·d)</c>。</para>
/// <para><b>阈值只有一套公式</b>：带起点 <see cref="BandStartCm"/> 是唯一锚点
/// <c>d_k = 2^k/(4·τ·tan(fov/2)/(H·C0))</c>；<see cref="SelectLevel(float,float,int,int,int,float)"/>
/// 由「<c>d ≥ d_k</c>」二分派生，不再另写 log2。边界规则写死：<b><c>d == d_k</c> 归 k</b>。</para>
/// </summary>
public static class GeometricError
{
    /// <summary>最大可表示层级：<c>1 &lt;&lt; 30</c> 仍在 int 内，再大即溢出语义。</summary>
    public const int MaxSupportedLevel = 30;

    /// <summary>第 <paramref name="level"/> 级的几何误差（半格，cm）。</summary>
    public static float ErrorCm(int level, int chunkSizeCm)
    {
        RequireLevel(level);
        RequireChunkSize(chunkSizeCm);

        // 先乘 0.5f 再乘块边：避免 level=30、chunk=4096 时 int 乘法溢出（2^42）。
        return (1 << level) * 0.5f * chunkSizeCm;
    }

    /// <summary>
    /// 第 <paramref name="level"/> 级在距离 <paramref name="distanceCm"/> 处的屏幕空间误差（像素）。
    /// 距离必须为正（0 距离的误差无定义，不返回 ∞ 冒充数值）。
    /// </summary>
    public static float Pixels(
        int level, int chunkSizeCm, float distanceCm,
        float verticalFovRad, int viewportHeightPx)
    {
        RequireLevel(level);
        RequireChunkSize(chunkSizeCm);
        RequireFov(verticalFovRad);
        RequireHeight(viewportHeightPx);

        if (!(distanceCm > 0f) || !float.IsFinite(distanceCm))
            throw new System.ArgumentOutOfRangeException(nameof(distanceCm), distanceCm, "距离必须为有限正数");

        float tanHalf = MathF.Tan(verticalFovRad * 0.5f);
        return ErrorCm(level, chunkSizeCm) * viewportHeightPx / (2f * tanHalf * distanceCm);
    }

    /// <summary>
    /// 第 <paramref name="level"/> 级负责距离带的起点（cm）：<c>d_k = 2^k·H·C0 / (4·τ·tan(fov/2))</c>，且 <c>d_0 = 0</c>。
    /// <para>语义：<c>k_max(d) ≥ k ⇔ d ≥ d_k</c>（<c>d == d_k</c> 归 k）；第 k 带覆盖 <c>[d_k, d_{k+1})</c>。
    /// 返回值是<b>距离（cm）</b>，不是带序号。</para>
    /// <para>这是本类唯一的阈值公式；<see cref="SelectLevel(float,float,int,int,int,float)"/> 只做「与 <c>d_k</c> 比较」的二分，
    /// 因此不存在「两套公式/两套阈值」的精确侧分歧。</para>
    /// </summary>
    public static float BandStartCm(
        int level, float tauPx, float verticalFovRad, int viewportHeightPx, int chunkSizeCm)
    {
        RequireLevel(level);
        RequireTau(tauPx);
        RequireFov(verticalFovRad);
        RequireHeight(viewportHeightPx);
        RequireChunkSize(chunkSizeCm);

        return BandStartFromScale(
            level, ThresholdScalePerCm(tauPx, verticalFovRad, viewportHeightPx, chunkSizeCm), nameof(level), level);
    }

    /// <summary>
    /// 选层：<c>max{k ∈ [0, maxLevel] : d ≥ d_k}</c>，由 <see cref="BandStartCm"/> 派生（同一公式、同一比较）。
    /// <para>复杂度 <c>O(log maxLevel)</c>，三角与除法只算一次。</para>
    /// </summary>
    public static int SelectLevel(
        float distanceCm, float verticalFovRad, int viewportHeightPx,
        int chunkSizeCm, int maxLevel,
        float tauPx = Tolerance.Lod.TauPx)
    {
        RequireChunkSize(chunkSizeCm);
        RequireFov(verticalFovRad);
        RequireHeight(viewportHeightPx);
        RequireMaxLevel(maxLevel);
        RequireTau(tauPx);

        // 距离非法（相机贴面/未初始化）时取最细级：保守，不放大误差。
        if (!(distanceCm > 0f) || !float.IsFinite(distanceCm))
            return 0;

        double scale = ThresholdScalePerCm(tauPx, verticalFovRad, viewportHeightPx, chunkSizeCm);

        // 二分 d_k：唯一判定是 d ≥ d_k（d == d_k 归 k）。
        int low = 0;
        int high = maxLevel;
        int best = 0;
        while (low <= high)
        {
            int mid = (low + high) >> 1;
            if (distanceCm >= BandStartFromScale(mid, scale, nameof(maxLevel), maxLevel))
            {
                best = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return best;
    }

    /// <summary>
    /// 带滞回的选层：升层要求 <c>d &gt; 1.3·d_{k}</c>，降层要求 <c>d &lt; d_{k-1}/1.3</c>，否则保持。
    /// <para>等价于 <c>Pixels(k) &lt; τ/1.3</c> / <c>Pixels(k-1) &gt; τ·1.3</c>（因为 <c>ε∝1/d</c>），
    /// 但锚点同源，不另算一套阈值。</para>
    /// <para><paramref name="previousLevel"/> &lt; 0 表示无历史；它不参与任何键（避免级联抖动）。</para>
    /// </summary>
    public static int SelectLevel(
        float distanceCm, float verticalFovRad, int viewportHeightPx,
        int chunkSizeCm, int maxLevel, int previousLevel,
        float tauPx = Tolerance.Lod.TauPx,
        float hysteresisRatio = Tolerance.Lod.HysteresisRatio)
    {
        int target = SelectLevel(distanceCm, verticalFovRad, viewportHeightPx, chunkSizeCm, maxLevel, tauPx);

        if (previousLevel < 0)
            return target;

        if (!(hysteresisRatio > 1f) || !float.IsFinite(hysteresisRatio))
            throw new System.ArgumentOutOfRangeException(nameof(hysteresisRatio), hysteresisRatio, "滞回比必须是大于 1 的有限值");

        int level = System.Math.Clamp(previousLevel, 0, maxLevel);
        if (!(distanceCm > 0f) || !float.IsFinite(distanceCm))
            return level;

        double scale = ThresholdScalePerCm(tauPx, verticalFovRad, viewportHeightPx, chunkSizeCm);

        while (level < target
               && distanceCm > hysteresisRatio * BandStartFromScale(level + 1, scale, nameof(previousLevel), previousLevel))
        {
            level++;
        }

        while (level > target
               && distanceCm < BandStartFromScale(level - 1, scale, nameof(previousLevel), previousLevel) / hysteresisRatio)
        {
            level--;
        }

        return level;
    }

    /// <summary>阈值斜率（1/cm）：<c>scale = 4·τ·tan(fov/2)/(H·C0)</c>，即 <c>d_k = 2^k / scale</c>。</summary>
    private static double ThresholdScalePerCm(
        float tauPx, float verticalFovRad, int viewportHeightPx, int chunkSizeCm)
        => 4.0 * tauPx * MathF.Tan(verticalFovRad * 0.5f) / ((double)viewportHeightPx * chunkSizeCm);

    /// <summary>唯一阈值公式：<c>d_0 = 0</c>，<c>d_k = 2^k / scale</c>。</summary>
    private static float BandStartFromScale(int level, double scale, string parameterName, int parameterValue)
    {
        if (level == 0)
            return 0f;

        double startCm = (1 << level) / scale;
        if (startCm > float.MaxValue)
            throw new System.ArgumentOutOfRangeException(
                parameterName, parameterValue, "该级的带起点超出 float 表示范围");

        return (float)startCm;
    }

    private static void RequireLevel(int level)
    {
        if (level < 0 || level > MaxSupportedLevel)
            throw new System.ArgumentOutOfRangeException(nameof(level), level, $"层级必须落在 [0, {MaxSupportedLevel}]");
    }

    private static void RequireChunkSize(int chunkSizeCm)
    {
        if (chunkSizeCm <= 0)
            throw new System.ArgumentOutOfRangeException(nameof(chunkSizeCm), chunkSizeCm, "分块边长必须为正");
    }

    private static void RequireFov(float verticalFovRad)
    {
        if (!(verticalFovRad > 0f) || !(verticalFovRad < MathF.PI))
            throw new System.ArgumentOutOfRangeException(nameof(verticalFovRad), verticalFovRad, "垂直 FOV 必须落在 (0, π) rad");
    }

    private static void RequireHeight(int viewportHeightPx)
    {
        if (viewportHeightPx <= 0)
            throw new System.ArgumentOutOfRangeException(nameof(viewportHeightPx), viewportHeightPx, "视口高度必须为正");
    }

    private static void RequireMaxLevel(int maxLevel)
    {
        if (maxLevel < 0 || maxLevel > MaxSupportedLevel)
            throw new System.ArgumentOutOfRangeException(nameof(maxLevel), maxLevel, $"最大层级必须落在 [0, {MaxSupportedLevel}]");
    }

    private static void RequireTau(float tauPx)
    {
        if (!(tauPx > 0f) || !float.IsFinite(tauPx))
            throw new System.ArgumentOutOfRangeException(nameof(tauPx), tauPx, "屏幕误差阈值必须为有限正数");
    }
}
