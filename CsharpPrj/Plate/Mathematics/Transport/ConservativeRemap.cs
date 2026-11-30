using System.Buffers;
using MathematicalAlgorithms.Fields;

namespace MathematicalAlgorithms.Transport;

/// <summary>
/// 守恒输运参数。
/// <para><see cref="Dt"/> 单位 s；<see cref="MaxCflSubsteps"/> 是 CFL 子步上限（≥ 1）；
/// <see cref="PositivityLimited"/> 打开施主通量限幅，保证 <c>rho ≥ 0</c>。</para>
/// </summary>
public readonly struct TransportOptions
{
    /// <summary>本次输运的时间步长（s）。</summary>
    public readonly double Dt;

    /// <summary>CFL 子步上限。</summary>
    public readonly int MaxCflSubsteps;

    /// <summary>是否启用正性限幅（施主格外出总通量 ≤ 自身质量）。</summary>
    public readonly bool PositivityLimited;

    public TransportOptions(double dt, int maxCflSubsteps, bool positivity)
    {
        if (!(dt > 0) || !double.IsFinite(dt))
            throw new ArgumentOutOfRangeException(nameof(dt), dt, "Dt 必须是有限正数");
        if (maxCflSubsteps < 1)
            throw new ArgumentOutOfRangeException(
                nameof(maxCflSubsteps), maxCflSubsteps, "MaxCflSubsteps 必须 ≥ 1");

        Dt = dt;
        MaxCflSubsteps = maxCflSubsteps;
        PositivityLimited = positivity;
    }
}

/// <summary>
/// 守恒输运（一阶迎风有限体积）：面通量成对相减，质量只在格间转移或从边界离开，
/// 绝不凭空消失。
/// <para>边界口径：流出世界的质量写入 <c>fluxAudit[0]</c>（累加）；流入世界的质量被忽略
/// （开放流出、封闭流入）。审计恒等式 <c>before = after + fluxAudit[0]</c>。</para>
/// <para>槽位契约：长度为 2 时，<c>fluxAudit[1]</c> 写入本次输运的总质量残差
/// <c>before - after - 本次流出</c>（覆盖写）。因此调用方应先清零 <c>fluxAudit</c>。</para>
/// <para>确定性：固定遍历顺序（x → y → z，格索引升序；稀疏版按各轴行序排序），
/// 固定子步数计算，无并行归约。</para>
/// <para>分配：仅从 <see cref="ArrayPool{T}"/> 租借长度为格数/活动格数的临时数组，调用结束归还。</para>
/// </summary>
public static class ConservativeRemap
{
    /// <summary>
    /// 全量输运：用速度场（cm/s）平流密度与相分数，原地更新。
    /// </summary>
    /// <param name="rho">密度（kg/cm³），长度 ≥ <see cref="Grid3.Total"/>；启用限幅时输出保证 ≥ 0。</param>
    /// <param name="phi">相分数 ∈ [0,1]，长度 ≥ <see cref="Grid3.Total"/>；输出被夹回 [0,1]。</param>
    /// <param name="wx">X 向速度（cm/s），长度 ≥ 格数。</param>
    /// <param name="wy">Y 向速度（cm/s），长度 ≥ 格数。</param>
    /// <param name="wz">Z 向速度（cm/s），长度 ≥ 格数。</param>
    /// <param name="grid">网格。</param>
    /// <param name="options">时间步与限幅参数。</param>
    /// <param name="fluxAudit">
    /// 边界通量账本（质量单位）：长度 0 跳过记账；长度 ≥ 1 槽 0 累加净边界流出；
    /// 长度 ≥ 2 槽 1 覆盖写本次总质量残差。
    /// </param>
    public static void Advect(
        Span<double> rho, Span<double> phi,
        ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz,
        in Grid3 grid, in TransportOptions options, Span<double> fluxAudit)
        => AdvectCore(rho, phi, wx, wy, wz, in grid, in options, null, default, fluxAudit);

    /// <summary>
    /// 全量输运（带实体掩码）：<paramref name="blocked"/> 非零的格是「不可穿透的实体」，
    /// 进出该格的面通量一律为零，该格自身的 <c>rho/phi</c> 不被改写。
    /// </summary>
    public static void Advect(
        Span<double> rho, Span<double> phi,
        ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz,
        in Grid3 grid, in TransportOptions options, ReadOnlySpan<byte> blocked, Span<double> fluxAudit)
        => AdvectCore(rho, phi, wx, wy, wz, in grid, in options, null, blocked, fluxAudit);

    /// <summary>
    /// 稀疏输运：只更新 <paramref name="active"/> 中的格及其面。
    /// <para>面的一侧不在活动集时按「边界」处理：从活动侧流出记入 <c>fluxAudit[0]</c>，
    /// 从外侧流入被忽略（封闭流入）。活动集为全格时与 <see cref="Advect"/> 逐位一致。</para>
    /// <para>调用方若希望接收格也被更新，应先对活动集调用
    /// <see cref="ActiveSet3.ExpandSixNeighbours"/> 形成闭包；否则闭包外的接收格保持不变，
    /// 离开活动集的质量按边界流出记账。</para>
    /// </summary>
    public static void AdvectActive(
        Span<double> rho, Span<double> phi,
        ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz,
        in Grid3 grid, in TransportOptions options, ActiveSet3 active, Span<double> fluxAudit)
    {
        ArgumentNullException.ThrowIfNull(active);
        AdvectCore(rho, phi, wx, wy, wz, in grid, in options, active, default, fluxAudit);
    }

    /// <summary>
    /// 稀疏输运（带实体掩码）：<paramref name="blocked"/> 非零的格是不可穿透实体，
    /// 松散格与实体格之间的面通量为零，<c>rho/phi</c> 不会平流进未破坏的实体。
    /// </summary>
    public static void AdvectActive(
        Span<double> rho, Span<double> phi,
        ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz,
        in Grid3 grid, in TransportOptions options, ActiveSet3 active,
        ReadOnlySpan<byte> blocked, Span<double> fluxAudit)
    {
        ArgumentNullException.ThrowIfNull(active);
        AdvectCore(rho, phi, wx, wy, wz, in grid, in options, active, blocked, fluxAudit);
    }

    private static void AdvectCore(
        Span<double> rho, Span<double> phi,
        ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz,
        in Grid3 grid, in TransportOptions options, ActiveSet3? active,
        ReadOnlySpan<byte> blocked, Span<double> fluxAudit)
    {
        int total = grid.Total;
        if (rho.Length < total)
            throw new ArgumentException($"rho 长度 {rho.Length} 小于格数 {total}", nameof(rho));
        if (phi.Length < total)
            throw new ArgumentException($"phi 长度 {phi.Length} 小于格数 {total}", nameof(phi));
        if (wx.Length < total)
            throw new ArgumentException($"wx 长度 {wx.Length} 小于格数 {total}", nameof(wx));
        if (wy.Length < total)
            throw new ArgumentException($"wy 长度 {wy.Length} 小于格数 {total}", nameof(wy));
        if (wz.Length < total)
            throw new ArgumentException($"wz 长度 {wz.Length} 小于格数 {total}", nameof(wz));
        if (blocked.Length != 0 && blocked.Length < total)
            throw new ArgumentException($"blocked 长度 {blocked.Length} 小于格数 {total}", nameof(blocked));

        int activeCount = total;
        if (active is not null)
        {
            ReadOnlySpan<int> items = active.Items;
            activeCount = items.Length;
            for (int k = 0; k < activeCount; k++)
            {
                if ((uint)items[k] >= (uint)total)
                    throw new ArgumentOutOfRangeException(nameof(active), items[k], "活动格索引越界");
            }
        }

        // 子步数：按最大分速度与步长估算 CFL，封顶 MaxCflSubsteps。
        // 稀疏路径只检查活动集及其 6 邻（这些是唯一会被读取的速度），不做全量扫描。
        double maxSpeed = active is null
            ? MaxSpeedFull(wx, wy, wz, total)
            : MaxSpeedSparse(active, in grid, wx, wy, wz);

        double cfl = options.Dt * maxSpeed / grid.StepCm;
        double wantedSubsteps = Math.Ceiling(cfl);
        if (!(wantedSubsteps >= 1.0))
            wantedSubsteps = 1.0;
        if (wantedSubsteps > options.MaxCflSubsteps)
            wantedSubsteps = options.MaxCflSubsteps;
        if (wantedSubsteps > int.MaxValue)
            wantedSubsteps = int.MaxValue;

        int substeps = (int)wantedSubsteps;
        double dtSub = options.Dt / substeps;
        double dtOverStep = dtSub / grid.StepCm;
        double cellVolume = grid.CellVolume;
        bool wantResidual = fluxAudit.Length > 1;

        double[] omegaRent = ArrayPool<double>.Shared.Rent(total);
        double[] rhoRent = ArrayPool<double>.Shared.Rent(total);
        double[] qRent = ArrayPool<double>.Shared.Rent(total);
        long[]? keyRent = null;
        int[]? order0Rent = null;
        int[]? order1Rent = null;
        int[]? order2Rent = null;
        try
        {
            Span<double> omega = omegaRent.AsSpan(0, total);
            Span<double> rhoNext = rhoRent.AsSpan(0, total);
            Span<double> qNext = qRent.AsSpan(0, total);

            double beforeMass = wantResidual ? SumMass(rho, in grid, active, total) : 0.0;
            double outflow = 0.0;

            if (active is null)
            {
                ComputeOutflowLimit(omega, wx, wy, wz, in grid, dtSub, options.PositivityLimited);

                for (int step = 0; step < substeps; step++)
                {
                    for (int i = 0; i < total; i++)
                    {
                        double r = rho[i];
                        rhoNext[i] = r;
                        qNext[i] = r * phi[i];
                    }

                    AdvectAxis(rhoNext, qNext, rho, phi, wx, omega, in grid, dtOverStep, 0, ref outflow, blocked);
                    AdvectAxis(rhoNext, qNext, rho, phi, wy, omega, in grid, dtOverStep, 1, ref outflow, blocked);
                    AdvectAxis(rhoNext, qNext, rho, phi, wz, omega, in grid, dtOverStep, 2, ref outflow, blocked);

                    for (int i = 0; i < total; i++)
                    {
                        double r = rhoNext[i];
                        // 限幅契约：启用正性限幅时输出保证 ≥ 0。整格排空时
                        // Σ(ω·|u|·dt/step) 在浮点上可能略超 1，留下 -ε；这里把契约落实。
                        if (options.PositivityLimited && r < 0.0) r = 0.0;
                        rho[i] = r;
                        phi[i] = r > 0.0 ? Math.Clamp(qNext[i] / r, 0.0, 1.0) : 0.0;
                    }
                }
            }
            else
            {
                if (activeCount > 0)
                {
                    keyRent = ArrayPool<long>.Shared.Rent(activeCount);
                    order0Rent = ArrayPool<int>.Shared.Rent(activeCount);
                    order1Rent = ArrayPool<int>.Shared.Rent(activeCount);
                    order2Rent = ArrayPool<int>.Shared.Rent(activeCount);

                    Span<int> orderX = order0Rent.AsSpan(0, activeCount);
                    Span<int> orderY = order1Rent.AsSpan(0, activeCount);
                    Span<int> orderZ = order2Rent.AsSpan(0, activeCount);

                    ComputeOutflowLimitSparse(omega, wx, wy, wz, in grid, dtSub,
                        options.PositivityLimited, active);

                    PrepareOrder(active, in grid, 0, keyRent, order0Rent);
                    PrepareOrder(active, in grid, 1, keyRent, order1Rent);
                    PrepareOrder(active, in grid, 2, keyRent, order2Rent);

                    ReadOnlySpan<int> items = active.Items;

                    for (int step = 0; step < substeps; step++)
                    {
                        for (int k = 0; k < activeCount; k++)
                        {
                            int i = items[k];
                            double r = rho[i];
                            rhoNext[i] = r;
                            qNext[i] = r * phi[i];
                        }

                        AdvectAxisSparse(rhoNext, qNext, rho, phi, wx, omega, in grid, dtOverStep, 0,
                            active, orderX, ref outflow, blocked);
                        AdvectAxisSparse(rhoNext, qNext, rho, phi, wy, omega, in grid, dtOverStep, 1,
                            active, orderY, ref outflow, blocked);
                        AdvectAxisSparse(rhoNext, qNext, rho, phi, wz, omega, in grid, dtOverStep, 2,
                            active, orderZ, ref outflow, blocked);

                        for (int k = 0; k < activeCount; k++)
                        {
                            int i = items[k];
                            double r = rhoNext[i];
                            // 同全量路径：把「输出 ≥ 0」的限幅契约落实，消除整格排空留下的 -ε。
                            if (options.PositivityLimited && r < 0.0) r = 0.0;
                            rho[i] = r;
                            phi[i] = r > 0.0 ? Math.Clamp(qNext[i] / r, 0.0, 1.0) : 0.0;
                        }
                    }
                }
            }

            double outflowMass = outflow * cellVolume;
            if (fluxAudit.Length > 0)
                fluxAudit[0] += outflowMass;

            if (wantResidual)
            {
                double afterMass = SumMass(rho, in grid, active, total);
                fluxAudit[1] = beforeMass - afterMass - outflowMass;
            }
        }
        finally
        {
            ArrayPool<double>.Shared.Return(omegaRent);
            ArrayPool<double>.Shared.Return(rhoRent);
            ArrayPool<double>.Shared.Return(qRent);
            if (keyRent is not null) ArrayPool<long>.Shared.Return(keyRent);
            if (order0Rent is not null) ArrayPool<int>.Shared.Return(order0Rent);
            if (order1Rent is not null) ArrayPool<int>.Shared.Return(order1Rent);
            if (order2Rent is not null) ArrayPool<int>.Shared.Return(order2Rent);
        }
    }

    private static double MaxSpeedFull(
        ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz, int total)
    {
        double maxSpeed = 0.0;
        for (int i = 0; i < total; i++)
            maxSpeed = Math.Max(maxSpeed, SpeedAt(i, wx, wy, wz));
        return maxSpeed;
    }

    /// <summary>稀疏路径：只检查活动格及其界内 6 邻（唯一会被读取的速度位置）。</summary>
    private static double MaxSpeedSparse(
        ActiveSet3 active, in Grid3 grid,
        ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz)
    {
        int nx = grid.Nx;
        int ny = grid.Ny;
        int nz = grid.Nz;
        int layer = nx * ny;
        ReadOnlySpan<int> items = active.Items;
        double maxSpeed = 0.0;

        for (int k = 0; k < items.Length; k++)
        {
            int index = items[k];
            int ix = index % nx;
            int rest = (index - ix) / nx;
            int iy = rest % ny;
            int iz = (rest - iy) / ny;

            maxSpeed = Math.Max(maxSpeed, SpeedAt(index, wx, wy, wz));
            if (ix > 0) maxSpeed = Math.Max(maxSpeed, SpeedAt(index - 1, wx, wy, wz));
            if (ix + 1 < nx) maxSpeed = Math.Max(maxSpeed, SpeedAt(index + 1, wx, wy, wz));
            if (iy > 0) maxSpeed = Math.Max(maxSpeed, SpeedAt(index - nx, wx, wy, wz));
            if (iy + 1 < ny) maxSpeed = Math.Max(maxSpeed, SpeedAt(index + nx, wx, wy, wz));
            if (iz > 0) maxSpeed = Math.Max(maxSpeed, SpeedAt(index - layer, wx, wy, wz));
            if (iz + 1 < nz) maxSpeed = Math.Max(maxSpeed, SpeedAt(index + layer, wx, wy, wz));
        }

        return maxSpeed;
    }

    private static double SpeedAt(
        int index, ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz)
    {
        double ax = wx[index];
        double ay = wy[index];
        double az = wz[index];
        if (!double.IsFinite(ax) || !double.IsFinite(ay) || !double.IsFinite(az))
            throw new ArgumentException($"速度场在格 {index} 处含非有限值", nameof(wx));

        return Math.Max(Math.Abs(ax), Math.Max(Math.Abs(ay), Math.Abs(az)));
    }

    private static double SumMass(
        ReadOnlySpan<double> rho, in Grid3 grid, ActiveSet3? active, int total)
    {
        double sum = 0.0;
        if (active is null)
        {
            for (int i = 0; i < total; i++)
                sum += rho[i];
        }
        else
        {
            ReadOnlySpan<int> items = active.Items;
            for (int k = 0; k < items.Length; k++)
                sum += rho[items[k]];
        }

        return sum * grid.CellVolume;
    }

    /// <summary>按各轴行序对活动格排序，使稀疏遍历与全量遍历的面顺序一致。</summary>
    private static void PrepareOrder(
        ActiveSet3 active, in Grid3 grid, int axis, long[] keys, int[] order)
    {
        ReadOnlySpan<int> items = active.Items;
        int nx = grid.Nx;
        int ny = grid.Ny;
        int nz = grid.Nz;

        for (int k = 0; k < items.Length; k++)
        {
            int index = items[k];
            order[k] = index;

            int ix = index % nx;
            int rest = (index - ix) / nx;
            int iy = rest % ny;
            int iz = (rest - iy) / ny;

            keys[k] = axis switch
            {
                0 => index,                        // (iz, iy, ix)
                1 => ((long)iz * nx + ix) * ny + iy, // (iz, ix, iy)
                _ => ((long)iy * nx + ix) * nz + iz, // (iy, ix, iz)
            };
        }

        Array.Sort(keys, order, 0, items.Length);
    }

    /// <summary>
    /// 施主限幅：每格外出速度之和必须 ≤ <c>step / dtSub</c>，否则按比例缩小该格所有外出面。
    /// <para>限幅只依赖速度与时间步，不依赖密度，因此对任意非负密度都保持非负。</para>
    /// </summary>
    private static void ComputeOutflowLimit(
        Span<double> omega, ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz,
        in Grid3 grid, double dtSub, bool limited)
    {
        if (!limited)
        {
            omega.Fill(1.0);
            return;
        }

        int nx = grid.Nx;
        int ny = grid.Ny;
        int nz = grid.Nz;
        int layer = nx * ny;
        double capacitySpeed = grid.StepCm / dtSub;
        int index = 0;

        for (int iz = 0; iz < nz; iz++)
        {
            for (int iy = 0; iy < ny; iy++)
            {
                for (int ix = 0; ix < nx; ix++, index++)
                    omega[index] = LimitAt(index, ix, iy, iz, nx, ny, layer, wx, wy, wz, capacitySpeed);
            }
        }
    }

    private static void ComputeOutflowLimitSparse(
        Span<double> omega, ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz,
        in Grid3 grid, double dtSub, bool limited, ActiveSet3 active)
    {
        int nx = grid.Nx;
        int ny = grid.Ny;
        int nz = grid.Nz;
        int layer = nx * ny;
        double capacitySpeed = grid.StepCm / dtSub;
        ReadOnlySpan<int> items = active.Items;

        if (!limited)
        {
            for (int k = 0; k < items.Length; k++)
                omega[items[k]] = 1.0;
            return;
        }

        for (int k = 0; k < items.Length; k++)
        {
            int index = items[k];
            int ix = index % nx;
            int rest = (index - ix) / nx;
            int iy = rest % ny;
            int iz = (rest - iy) / ny;
            omega[index] = LimitAt(index, ix, iy, iz, nx, ny, layer, wx, wy, wz, capacitySpeed);
        }
    }

    private static double LimitAt(
        int index, int ix, int iy, int iz, int nx, int ny, int layer,
        ReadOnlySpan<double> wx, ReadOnlySpan<double> wy, ReadOnlySpan<double> wz,
        double capacitySpeed)
    {
        double outflow = 0.0;

        double xMinus = ix > 0 ? FluxForm.FaceVelocity(wx[index - 1], wx[index]) : wx[index];
        if (xMinus < 0.0)
            outflow -= xMinus;

        double xPlus = ix < nx - 1 ? FluxForm.FaceVelocity(wx[index], wx[index + 1]) : wx[index];
        if (xPlus > 0.0)
            outflow += xPlus;

        double yMinus = iy > 0 ? FluxForm.FaceVelocity(wy[index - nx], wy[index]) : wy[index];
        if (yMinus < 0.0)
            outflow -= yMinus;

        double yPlus = iy < ny - 1 ? FluxForm.FaceVelocity(wy[index], wy[index + nx]) : wy[index];
        if (yPlus > 0.0)
            outflow += yPlus;

        double zMinus = iz > 0 ? FluxForm.FaceVelocity(wz[index - layer], wz[index]) : wz[index];
        if (zMinus < 0.0)
            outflow -= zMinus;

        double zPlus = index + layer < wz.Length ? FluxForm.FaceVelocity(wz[index], wz[index + layer]) : wz[index];
        if (zPlus > 0.0)
            outflow += zPlus;

        return outflow > 0.0 ? Math.Min(1.0, capacitySpeed / outflow) : 1.0;
    }

    private static void AdvectAxis(
        Span<double> rhoNext, Span<double> qNext,
        ReadOnlySpan<double> rho, ReadOnlySpan<double> phi,
        ReadOnlySpan<double> velocity, ReadOnlySpan<double> omega,
        in Grid3 grid, double dtOverStep, int axis, ref double outflow,
        ReadOnlySpan<byte> blocked)
    {
        int nx = grid.Nx;
        int ny = grid.Ny;
        int nz = grid.Nz;

        switch (axis)
        {
            case 0:
                for (int iz = 0; iz < nz; iz++)
                {
                    for (int iy = 0; iy < ny; iy++)
                    {
                        int rowBase = (iz * ny + iy) * nx;
                        int first = rowBase;
                        if (velocity[first] < 0.0 && !IsBlocked(blocked, first))
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, first, velocity[first], dtOverStep, ref outflow);

                        for (int ix = 0; ix < nx - 1; ix++)
                        {
                            int a = rowBase + ix;
                            ApplyInteriorFace(rhoNext, qNext, rho, phi, omega, velocity, a, a + 1, dtOverStep, blocked);
                        }

                        int last = rowBase + nx - 1;
                        if (velocity[last] > 0.0 && !IsBlocked(blocked, last))
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, last, velocity[last], dtOverStep, ref outflow);
                    }
                }
                return;

            case 1:
                for (int iz = 0; iz < nz; iz++)
                {
                    for (int ix = 0; ix < nx; ix++)
                    {
                        int first = (iz * ny) * nx + ix;
                        if (velocity[first] < 0.0 && !IsBlocked(blocked, first))
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, first, velocity[first], dtOverStep, ref outflow);

                        for (int iy = 0; iy < ny - 1; iy++)
                        {
                            int a = (iz * ny + iy) * nx + ix;
                            ApplyInteriorFace(rhoNext, qNext, rho, phi, omega, velocity, a, a + nx, dtOverStep, blocked);
                        }

                        int last = (iz * ny + ny - 1) * nx + ix;
                        if (velocity[last] > 0.0 && !IsBlocked(blocked, last))
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, last, velocity[last], dtOverStep, ref outflow);
                    }
                }
                return;

            case 2:
                for (int iy = 0; iy < ny; iy++)
                {
                    for (int ix = 0; ix < nx; ix++)
                    {
                        int first = iy * nx + ix;
                        if (velocity[first] < 0.0 && !IsBlocked(blocked, first))
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, first, velocity[first], dtOverStep, ref outflow);

                        for (int iz = 0; iz < nz - 1; iz++)
                        {
                            int a = (iz * ny + iy) * nx + ix;
                            ApplyInteriorFace(rhoNext, qNext, rho, phi, omega, velocity, a, a + nx * ny, dtOverStep, blocked);
                        }

                        int last = ((nz - 1) * ny + iy) * nx + ix;
                        if (velocity[last] > 0.0 && !IsBlocked(blocked, last))
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, last, velocity[last], dtOverStep, ref outflow);
                    }
                }
                return;

            default:
                throw new ArgumentOutOfRangeException(nameof(axis), axis, "轴必须是 0/1/2");
        }
    }

    private static void AdvectAxisSparse(
        Span<double> rhoNext, Span<double> qNext,
        ReadOnlySpan<double> rho, ReadOnlySpan<double> phi,
        ReadOnlySpan<double> velocity, ReadOnlySpan<double> omega,
        in Grid3 grid, double dtOverStep, int axis, ActiveSet3 active, ReadOnlySpan<int> order,
        ref double outflow, ReadOnlySpan<byte> blocked)
    {
        int nx = grid.Nx;
        int ny = grid.Ny;
        int nz = grid.Nz;
        int layer = nx * ny;

        for (int k = 0; k < order.Length; k++)
        {
            int index = order[k];
            if (IsBlocked(blocked, index)) continue;

            int ix = index % nx;
            int rest = (index - ix) / nx;
            int iy = rest % ny;
            int iz = (rest - iy) / ny;

            switch (axis)
            {
                case 0:
                    if (ix == 0)
                    {
                        if (velocity[index] < 0.0)
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, velocity[index], dtOverStep, ref outflow);
                    }
                    else if (!active.Contains(index - 1))
                    {
                        if (!IsBlocked(blocked, index - 1))
                        {
                            double u = FluxForm.FaceVelocity(velocity[index - 1], velocity[index]);
                            if (u < 0.0)
                                ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, u, dtOverStep, ref outflow);
                        }
                    }

                    if (ix + 1 < nx)
                    {
                        int next = index + 1;
                        if (active.Contains(next))
                            ApplyInteriorFace(rhoNext, qNext, rho, phi, omega, velocity, index, next, dtOverStep, blocked);
                        else if (!IsBlocked(blocked, next))
                        {
                            double u = FluxForm.FaceVelocity(velocity[index], velocity[next]);
                            if (u > 0.0)
                                ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, u, dtOverStep, ref outflow);
                        }
                    }
                    else if (velocity[index] > 0.0)
                    {
                        ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, velocity[index], dtOverStep, ref outflow);
                    }
                    break;

                case 1:
                    if (iy == 0)
                    {
                        if (velocity[index] < 0.0)
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, velocity[index], dtOverStep, ref outflow);
                    }
                    else if (!active.Contains(index - nx))
                    {
                        if (!IsBlocked(blocked, index - nx))
                        {
                            double u = FluxForm.FaceVelocity(velocity[index - nx], velocity[index]);
                            if (u < 0.0)
                                ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, u, dtOverStep, ref outflow);
                        }
                    }

                    if (iy + 1 < ny)
                    {
                        int next = index + nx;
                        if (active.Contains(next))
                            ApplyInteriorFace(rhoNext, qNext, rho, phi, omega, velocity, index, next, dtOverStep, blocked);
                        else if (!IsBlocked(blocked, next))
                        {
                            double u = FluxForm.FaceVelocity(velocity[index], velocity[next]);
                            if (u > 0.0)
                                ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, u, dtOverStep, ref outflow);
                        }
                    }
                    else if (velocity[index] > 0.0)
                    {
                        ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, velocity[index], dtOverStep, ref outflow);
                    }
                    break;

                default:
                    if (iz == 0)
                    {
                        if (velocity[index] < 0.0)
                            ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, velocity[index], dtOverStep, ref outflow);
                    }
                    else if (!active.Contains(index - layer))
                    {
                        if (!IsBlocked(blocked, index - layer))
                        {
                            double u = FluxForm.FaceVelocity(velocity[index - layer], velocity[index]);
                            if (u < 0.0)
                                ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, u, dtOverStep, ref outflow);
                        }
                    }

                    if (iz + 1 < nz)
                    {
                        int next = index + layer;
                        if (active.Contains(next))
                            ApplyInteriorFace(rhoNext, qNext, rho, phi, omega, velocity, index, next, dtOverStep, blocked);
                        else if (!IsBlocked(blocked, next))
                        {
                            double u = FluxForm.FaceVelocity(velocity[index], velocity[next]);
                            if (u > 0.0)
                                ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, u, dtOverStep, ref outflow);
                        }
                    }
                    else if (velocity[index] > 0.0)
                    {
                        ApplyOutflow(rhoNext, qNext, rho, phi, omega, index, velocity[index], dtOverStep, ref outflow);
                    }
                    break;
            }
        }
    }

    private static void ApplyInteriorFace(
        Span<double> rhoNext, Span<double> qNext,
        ReadOnlySpan<double> rho, ReadOnlySpan<double> phi,
        ReadOnlySpan<double> omega, ReadOnlySpan<double> velocity,
        int a, int b, double dtOverStep, ReadOnlySpan<byte> blocked)
    {
        if (IsBlocked(blocked, a) || IsBlocked(blocked, b))
            return;

        double u = FluxForm.FaceVelocity(velocity[a], velocity[b]);
        if (u == 0.0)
            return;

        int donor = u > 0.0 ? a : b;
        int receiver = u > 0.0 ? b : a;

        // 施主出账必须带密度符号：<c>amount = dt/step · ω · |u| · rho_donor</c>。
        // 不能用 <c>|u·rho|</c>：当 rho_donor &lt; 0 时，那会把「移走负质量」写成「再减一个正量」，
        // 施主每步按 |rho| 放大成更负，接收格同步累出等量正值（总量守衡、负密度却指数增长）。
        double amount = dtOverStep * omega[donor] * Math.Abs(u) * rho[donor];
        rhoNext[donor] -= amount;
        rhoNext[receiver] += amount;

        double phaseAmount = amount * phi[donor];
        qNext[donor] -= phaseAmount;
        qNext[receiver] += phaseAmount;
    }

    private static void ApplyOutflow(
        Span<double> rhoNext, Span<double> qNext,
        ReadOnlySpan<double> rho, ReadOnlySpan<double> phi,
        ReadOnlySpan<double> omega, int index, double velocity,
        double dtOverStep, ref double outflow)
    {
        double amount = FluxForm.TransferCoefficient(dtOverStep, velocity, omega[index]) * rho[index];
        rhoNext[index] -= amount;
        qNext[index] -= amount * phi[index];
        outflow += amount;
    }

    /// <summary>实体掩码查询：掩码为空表示无实体墙（保持全开放口径）。</summary>
    private static bool IsBlocked(ReadOnlySpan<byte> blocked, int index) =>
        (uint)index < (uint)blocked.Length && blocked[index] != 0;
}
