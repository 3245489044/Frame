namespace MathematicalAlgorithms.Transport;

/// <summary>物质格相态：材质、密度、完整相三者联合判定的唯一分类。</summary>
public enum SubstancePhase : byte
{
    /// <summary>空气：无材质或无质量（完整相不再参与空气判定，phi=0 仍属松散相）。</summary>
    Empty = 0,

    /// <summary>松散相：有材质、有质量，但完整相不足以视为整块实体。</summary>
    Loose = 1,

    /// <summary>整块实体：材质非空、密度高于下限且完整相过半。</summary>
    Solid = 2,
}

/// <summary>
/// 物质相态判据（纯函数、无状态）：实体 / 松散 / 空气的唯一口径。
/// <para>实体：<c>material ≠ 0 ∧ rho &gt; <see cref="RhoMin"/> ∧ phi &gt; <see cref="SolidPhi"/></c>。</para>
/// <para>松散：<c>material ≠ 0 ∧ rho &gt; <see cref="RhoMin"/> ∧ phi ≤ <see cref="SolidPhi"/></c>。</para>
/// <para>空气：<c>material = 0 ∨ rho ≤ <see cref="RhoMin"/></c>。完整相不参与空气判定：
/// <c>phi = 0</c> 的坑内物质仍是松散相，必须与碎片走同一条输运/派生路径。</para>
/// <para><c>phiAir</c> 参数仅为 ABI 兼容保留，不再参与判定。</para>
/// <para>支撑：下方格必须是整块实体（松散物质不支撑上层）；世界底面的判定由调用方处理。</para>
/// </summary>
public static class SubstancePhaseRules
{
    /// <summary>完整相阈值：<c>phi</c> 高于它才视为整块实体（碰撞/渲染/页同口径）。</summary>
    public const double SolidPhi = 0.5;

    /// <summary>质量密度下限（kg/cm³）：低于它视为该格无物质。</summary>
    public const double RhoMin = 1e-12;

    /// <summary>是否整块实体。</summary>
    public static bool IsSolid(int material, double rho, double phi)
        => material != 0 && rho > RhoMin && phi > SolidPhi;

    /// <summary>是否松散相（有材质、有质量，但未成整块）。</summary>
    public static bool IsLoose(int material, double rho, double phi)
        => material != 0 && rho > RhoMin && phi <= SolidPhi;

    /// <summary>是否空气（无材质或无质量；完整相不参与判定）。</summary>
    public static bool IsEmpty(int material, double rho, double phi)
        => material == 0 || rho <= RhoMin;

    /// <summary>ABI 兼容重载；<c>phiAir</c> 不再参与判定。</summary>
    public static bool IsEmpty(int material, double rho, double phi, double phiAir)
        => IsEmpty(material, rho, phi);

    /// <summary>相态分类：空气优先，其次整块，最后松散（三者互斥且完备）。</summary>
    public static SubstancePhase Classify(int material, double rho, double phi, double phiAir)
    {
        if (IsEmpty(material, rho, phi, phiAir)) return SubstancePhase.Empty;
        return IsSolid(material, rho, phi) ? SubstancePhase.Solid : SubstancePhase.Loose;
    }

    /// <summary>下方格是否支撑本格：只有整块实体传递支撑，松散物质不支撑上层。</summary>
    public static bool Supports(int belowMaterial, double belowRho, double belowPhi)
        => IsSolid(belowMaterial, belowRho, belowPhi);

    /// <summary>
    /// 松散格是否仍处于唤醒态（任一条件成立）：无支撑、速度高于停表阈值、本步完整相变化超过阈值。
    /// <para><paramref name="speed"/> 为速度矢量模长（cm/s）；<paramref name="phiDelta"/> 为本步
    /// <c>|phi - phiPrev|</c>。</para>
    /// </summary>
    public static bool IsAwake(
        bool supported, double speed, double phiDelta, double sleepSpeed, double phiEpsilon)
        => !supported || speed > sleepSpeed || phiDelta > phiEpsilon;
}
