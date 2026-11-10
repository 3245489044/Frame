namespace Physics2D;

/// <summary>
/// 2D 刚体世界。确定性：只依赖调用序列与既有状态，不使用 Random / 时钟；
/// 迭代顺序 = AddBody 顺序，碰撞对按 (i &lt; j) 字典序遍历。
/// </summary>
public class PhysicsWorld
{
    /// <summary>刚体 + 仅求解器可见的状态（睡眠计时/抓取偏移/帧内拖拽位移）。</summary>
    private sealed class BodyState
    {
        public PhysicsBody Body = null!;
        public double SleepTimer;
        public Vec2 GrabOffset;
        public Vec2 DragDelta;
    }

    private const int ContactIterations = 4;

    private readonly List<int> _solveOrder = new();

    private readonly PhysicsSettings _settings;
    private readonly List<BodyState> _ordered = new();
    private readonly Dictionary<int, BodyState> _map = new();
    private readonly List<PhysicsBody> _view = new();
    private readonly List<Rect> _snapTargets = new();

    private double _accumulator;
    private BodyState? _dragging;

    public PhysicsWorld(PhysicsSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public PhysicsSettings Settings => _settings;

    /// <summary>按 AddBody 顺序返回全部刚体（只读视图）。</summary>
    public IReadOnlyList<PhysicsBody> Bodies => _view;

    public void AddBody(PhysicsBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (_map.ContainsKey(body.Id))
        {
            throw new ArgumentException($"重复的刚体 Id: {body.Id}", nameof(body));
        }

        var state = new BodyState { Body = body };
        _map.Add(body.Id, state);
        _ordered.Add(state);
        _view.Add(body);
    }

    public void RemoveBody(int id)
    {
        if (!_map.TryGetValue(id, out var state))
        {
            return;
        }

        if (ReferenceEquals(_dragging, state))
        {
            _dragging = null;
        }

        _map.Remove(id);
        _ordered.Remove(state);
        _view.Remove(state.Body);
    }

    public PhysicsBody? GetBody(int id) => _map.TryGetValue(id, out var state) ? state.Body : null;

    /// <summary>
    /// 开始拖拽。pointer 为按下的指针位置（世界坐标）；内部记录抓取偏移，
    /// 使拖动期 Position = pointer + 偏移（不跳变）。吸附固定体拒绝拖拽（需先 ReleaseSnap）。
    /// </summary>
    public void BeginDrag(int id, Vec2 pointer)
    {
        if (!_map.TryGetValue(id, out var state))
        {
            return;
        }

        if (state.Body.IsSnapped)
        {
            return;
        }

        var body = state.Body;
        body.IsGrabbed = true;
        body.IsSleeping = false;
        body.Velocity = Vec2.Zero;
        state.SleepTimer = 0d;
        state.GrabOffset = body.Position - pointer;
        state.DragDelta = Vec2.Zero;
        _dragging = state;
    }

    /// <summary>拖拽期每帧调用：位置直接跟随指针（含抓取偏移），位移累加用于估计速度。</summary>
    public void UpdateDrag(Vec2 pointer)
    {
        if (_dragging is null)
        {
            return;
        }

        var body = _dragging.Body;
        var target = ClampInside(pointer + _dragging.GrabOffset, body.Size);
        _dragging.DragDelta += target - body.Position;
        body.Position = target;
    }

    /// <summary>松手：以传入的指针速度作为初速（px/s），恢复自由运动。</summary>
    public void EndDrag(Vec2 pointerVelocity)
    {
        if (_dragging is null)
        {
            return;
        }

        var body = _dragging.Body;
        body.IsGrabbed = false;
        body.Velocity = pointerVelocity;
        _dragging.DragDelta = Vec2.Zero;
        _dragging = null;
    }

    /// <summary>显式释放吸附固定：恢复为可拖拽/可积分的自由刚体。</summary>
    public bool ReleaseSnap(int id)
    {
        if (!_map.TryGetValue(id, out var state) || !state.Body.IsSnapped)
        {
            return false;
        }

        state.Body.IsSnapped = false;
        state.Body.IsSleeping = false;
        state.Body.Velocity = Vec2.Zero;
        state.SleepTimer = 0d;
        return true;
    }

    /// <summary>
    /// 设置吸附目标槽表（真实卡位矩形，通常来自刷新快照 <c>SnapshotOf(form).Cards</c>）。
    /// 传 null 或空表 ⇒ 清空槽表，此后**不做任何吸附**（除非显式打开
    /// <see cref="PhysicsSettings.UseGridSnapFallback"/> 走网格兜底）。
    /// 槽表是吸附的唯一真源：宁可松手就地停住，也不吸到布局里不存在的位置。
    /// </summary>
    public void SetSnapTargets(IReadOnlyList<Rect>? slots)
    {
        _snapTargets.Clear();
        if (slots is null)
        {
            return;
        }

        for (int i = 0; i < slots.Count; i++)
        {
            _snapTargets.Add(slots[i]);
        }
    }

    /// <summary>
    /// 推进一帧真实时长。内部按 FixedStep 累加，单帧最多 MaxSubSteps 步；
    /// 超出预算的余量直接丢弃（防死亡螺旋）。
    /// </summary>
    public void Step(double frameSeconds)
    {
        if (frameSeconds <= 0d)
        {
            return;
        }

        if (_dragging is not null)
        {
            // 拖拽期速度由帧内位移差分估计：v = Δp / frameSeconds
            _dragging.Body.Velocity = _dragging.DragDelta * (1d / frameSeconds);
            _dragging.DragDelta = Vec2.Zero;
        }

        double h = _settings.FixedStep;
        if (h <= 0d)
        {
            return;
        }

        int maxSubSteps = Math.Max(1, _settings.MaxSubSteps);
        double maxAccumulated = h * maxSubSteps;

        _accumulator += frameSeconds;
        if (_accumulator > maxAccumulated)
        {
            _accumulator = maxAccumulated;
        }

        while (_accumulator >= h)
        {
            StepOnce(h);
            _accumulator -= h;
        }
    }

    private void StepOnce(double h)
    {
        double damping = Math.Exp(-Math.Max(0d, _settings.LinearDamping) * h);
        var gravity = _settings.Gravity;

        for (int i = 0; i < _ordered.Count; i++)
        {
            var body = _ordered[i].Body;
            if (body.IsGrabbed || body.IsSnapped || body.IsSleeping)
            {
                continue;
            }

            body.Velocity += gravity * h;
            body.Velocity *= damping;
            body.Position += body.Velocity * h;
        }

        // 静息阈值：单子步重力增量级的速度视为"接触"，按非弹性处理（只吸能、不反弹），
        // 否则支撑面每子步都会被重力重新压入，速度永远高于 SleepSpeed（永不睡眠）。
        double restSpeed = Math.Max(Math.Max(0d, _settings.SleepSpeed), Math.Max(Math.Abs(gravity.X), Math.Abs(gravity.Y)) * h * 2d);

        // 边界与卡片对交替求解：支撑面的零速需要在同一子步内沿接触链向上传播，
        // 否则每子步重力增量会残留在被支撑体上，速度永远高于 SleepSpeed。
        for (int iteration = 0; iteration < ContactIterations; iteration++)
        {
            RunBoundsPass(restSpeed);
            ResolveBodyPairs(restSpeed);
        }

        // 分离可能把刚体推出边界，最后再夹一次。
        RunBoundsPass(restSpeed);

        // 收尾再解一遍卡片对：边界夹取会把贴地卡抬回界内、与上方卡重新产生亚像素重叠，
        // 末尾以一次分离收口，保证"子步结束时接触对恰好贴合（重叠 = 0）"，
        // 睡眠体也因此冻结在零重叠状态（贴地卡在该遍里不可推动，不会越界）。
        ResolveBodyPairs(restSpeed);

        // 支撑收敛：把"贴着支撑面且下坠很慢"的法向速度清零，否则重力增量会让刚体
        // 永远停在略高于 SleepSpeed 的极限环里（叠放卡永不睡眠）。
        ClampSupportedVelocities(restSpeed);

        UpdateSleep(h);
        TrySnap();
    }

    private void ClampSupportedVelocities(double restSpeed)
    {
        var bounds = _settings.Bounds;
        bool hasBounds = bounds.Width > 0d && bounds.Height > 0d;

        for (int i = 0; i < _ordered.Count; i++)
        {
            var body = _ordered[i].Body;
            if (body.IsGrabbed || body.IsSnapped || body.IsSleeping)
            {
                continue;
            }

            if (body.Velocity.Y < 0d || body.Velocity.Y > restSpeed)
            {
                continue;
            }

            double bodyBottom = body.Position.Y + body.Size.Y;
            bool supported = hasBounds && bodyBottom >= bounds.Bottom - 0.5d;

            if (!supported)
            {
                for (int j = 0; j < _ordered.Count; j++)
                {
                    if (j == i)
                    {
                        continue;
                    }

                    var other = _ordered[j].Body;
                    double horizontalOverlap = Math.Min(body.Position.X + body.Size.X, other.Position.X + other.Size.X)
                                               - Math.Max(body.Position.X, other.Position.X);
                    if (horizontalOverlap <= 0.5d)
                    {
                        continue;
                    }

                    // 必须真正接触：对方顶边 ≈ 自身底边（允许 1px 穿透容差）。
                    // 不能用"对方底边更低"判定，否则隔着空隙的下方卡片会被误当成支撑。
                    double gap = other.Position.Y - bodyBottom;
                    if (gap <= 0.5d && gap >= -1d)
                    {
                        supported = true;
                        break;
                    }
                }
            }

            if (supported)
            {
                body.Velocity = new Vec2(body.Velocity.X, 0d);
            }
        }
    }

    private void RunBoundsPass(double restSpeed)
    {
        for (int i = 0; i < _ordered.Count; i++)
        {
            ResolveBounds(_ordered[i], restSpeed);
        }
    }

    private void ResolveBounds(BodyState state, double restSpeed)
    {
        var bounds = _settings.Bounds;
        if (bounds.Width <= 0d || bounds.Height <= 0d)
        {
            return;
        }

        var body = state.Body;
        if (body.IsGrabbed || body.IsSnapped)
        {
            return;
        }

        double restitution = ClampRestitution(_settings.Restitution);
        double tangential = Math.Exp(-Math.Max(0d, _settings.LinearDamping));

        var position = body.Position;
        var velocity = body.Velocity;
        bool hit = false;

        if (position.X < bounds.X)
        {
            position.X = bounds.X;
            if (velocity.X < 0d)
            {
                velocity.X = Math.Abs(velocity.X) <= restSpeed ? 0d : -velocity.X * restitution;
                velocity.Y *= tangential;
                hit = true;
            }
        }
        else if (position.X + body.Size.X > bounds.Right)
        {
            position.X = bounds.Right - body.Size.X;
            if (velocity.X > 0d)
            {
                velocity.X = Math.Abs(velocity.X) <= restSpeed ? 0d : -velocity.X * restitution;
                velocity.Y *= tangential;
                hit = true;
            }
        }

        if (position.Y < bounds.Y)
        {
            position.Y = bounds.Y;
            if (velocity.Y < 0d)
            {
                velocity.Y = Math.Abs(velocity.Y) <= restSpeed ? 0d : -velocity.Y * restitution;
                velocity.X *= tangential;
                hit = true;
            }
        }
        else if (position.Y + body.Size.Y > bounds.Bottom)
        {
            position.Y = bounds.Bottom - body.Size.Y;
            if (velocity.Y > 0d)
            {
                velocity.Y = Math.Abs(velocity.Y) <= restSpeed ? 0d : -velocity.Y * restitution;
                velocity.X *= tangential;
                hit = true;
            }
        }

        body.Position = position;
        body.Velocity = velocity;

        if (hit && body.IsSleeping)
        {
            Wake(state);
        }
    }

    /// <summary>
    /// 卡片对求解。遍历顺序 = 底边从低到高（同高按插入序）：先让"被地板托住"的卡充当
    /// 不可推动支撑，再把分离量逐层往上送。这样单遍即可让垂直堆叠精确贴合（重叠 = 0），
    /// 且不会把贴地卡压出边界（否则下一次边界夹取又会重新制造亚像素重叠）。
    /// </summary>
    private void ResolveBodyPairs(double restSpeed)
    {
        int count = _ordered.Count;
        if (count < 2)
        {
            return;
        }

        double restitution = ClampRestitution(_settings.Restitution);
        double tangential = Math.Exp(-Math.Max(0d, _settings.LinearDamping));

        _solveOrder.Clear();
        for (int i = 0; i < count; i++)
        {
            _solveOrder.Add(i);
        }

        _solveOrder.Sort((x, y) =>
        {
            double bottomX = _ordered[x].Body.Position.Y + _ordered[x].Body.Size.Y;
            double bottomY = _ordered[y].Body.Position.Y + _ordered[y].Body.Size.Y;
            int byBottom = bottomY.CompareTo(bottomX);
            return byBottom != 0 ? byBottom : x.CompareTo(y);
        });

        for (int outer = 0; outer < count; outer++)
        {
            int i = _solveOrder[outer];
            var stateA = _ordered[i];
            var bodyA = stateA.Body;

            for (int inner = outer + 1; inner < count; inner++)
            {
                int j = _solveOrder[inner];
                var stateB = _ordered[j];
                var bodyB = stateB.Body;

                // 双方都不动（睡眠或吸附）时无需求解；睡眠体在被推动时才醒。
                bool aStatic = bodyA.IsSnapped || bodyA.IsSleeping;
                bool bStatic = bodyB.IsSnapped || bodyB.IsSleeping;
                if (aStatic && bStatic)
                {
                    continue;
                }

                double overlapX = Math.Min(bodyA.Position.X + bodyA.Size.X, bodyB.Position.X + bodyB.Size.X)
                                  - Math.Max(bodyA.Position.X, bodyB.Position.X);
                if (overlapX <= 0d)
                {
                    continue;
                }

                double overlapY = Math.Min(bodyA.Position.Y + bodyA.Size.Y, bodyB.Position.Y + bodyB.Size.Y)
                                  - Math.Max(bodyA.Position.Y, bodyB.Position.Y);
                if (overlapY <= 0d)
                {
                    continue;
                }

                // 只有"被真正运动的邻居撞到"才唤醒睡眠体；静息接触的亚像素抖动不唤醒，
                // 否则堆叠卡会互相唤醒、永不休眠。
                if (bodyA.IsSleeping && !bodyB.IsSleeping && bodyB.Velocity.Length > _settings.SleepSpeed)
                {
                    Wake(stateA);
                }

                if (bodyB.IsSleeping && !bodyA.IsSleeping && bodyA.Velocity.Length > _settings.SleepSpeed)
                {
                    Wake(stateB);
                }

                // 贴地/吸附 = 位置不可推动（速度仍参与冲量），保证分离不越界、不反弹
                bool aMovable = !bodyA.IsSnapped && !IsGrounded(bodyA);
                bool bMovable = !bodyB.IsSnapped && !IsGrounded(bodyB);

                // 法向 n 由 A 指向 B（A 在左/上时为正），分离与冲量都按此约定
                if (overlapX < overlapY)
                {
                    double direction = bodyA.Position.X + (bodyA.Size.X * 0.5d)
                                       <= bodyB.Position.X + (bodyB.Size.X * 0.5d) ? 1d : -1d;
                    Separate(bodyA, bodyB, aMovable, bMovable, overlapX, new Vec2(direction, 0d), restitution, tangential, restSpeed);
                }
                else
                {
                    double direction = bodyA.Position.Y + (bodyA.Size.Y * 0.5d)
                                       <= bodyB.Position.Y + (bodyB.Size.Y * 0.5d) ? 1d : -1d;
                    Separate(bodyA, bodyB, aMovable, bMovable, overlapY, new Vec2(0d, direction), restitution, tangential, restSpeed);
                }
            }
        }
    }

    /// <summary>贴地判定：底边与世界边界底边贴合（0.5px 容差）。</summary>
    private bool IsGrounded(PhysicsBody body)
    {
        var bounds = _settings.Bounds;
        return bounds.Height > 0d && body.Position.Y + body.Size.Y >= bounds.Bottom - 0.5d;
    }

    /// <summary>
    /// 沿单位法向 normal 分离一对刚体：按最小平移量推开（吸附体视为不可推动），
    /// 接近时按恢复系数施加等质量冲量，切向速度按阻尼因子衰减。
    /// </summary>
    private static void Separate(
        PhysicsBody a,
        PhysicsBody b,
        bool aMovable,
        bool bMovable,
        double overlap,
        Vec2 normal,
        double restitution,
        double tangential,
        double restSpeed)
    {
        if (aMovable && bMovable)
        {
            var shift = normal * (overlap * 0.5d);
            a.Position -= shift;
            b.Position += shift;
        }
        else if (aMovable)
        {
            a.Position -= normal * overlap;
        }
        else if (bMovable)
        {
            b.Position += normal * overlap;
        }
        else
        {
            return;
        }

        // normal 由 A 指向 B：相对法向速度 > 0 表示两者互相接近
        double relativeNormal = ((a.Velocity.X - b.Velocity.X) * normal.X)
                                + ((a.Velocity.Y - b.Velocity.Y) * normal.Y);
        if (relativeNormal > 0d)
        {
            if (relativeNormal <= restSpeed)
            {
                // 静息接触：只吸收接近速度（等效 e = 0），不反弹，让速度逐子步收敛到 0。
                double restingImpulse = aMovable && bMovable ? relativeNormal * 0.5d : relativeNormal;
                if (aMovable)
                {
                    a.Velocity -= normal * restingImpulse;
                }

                if (bMovable)
                {
                    b.Velocity += normal * restingImpulse;
                }
            }
            else if (aMovable && bMovable)
            {
                double impulse = (1d + restitution) * relativeNormal * 0.5d;
                a.Velocity -= normal * impulse;
                b.Velocity += normal * impulse;
            }
            else if (aMovable)
            {
                a.Velocity -= normal * ((1d + restitution) * relativeNormal);
            }
            else
            {
                b.Velocity += normal * ((1d + restitution) * relativeNormal);
            }
        }

        if (aMovable)
        {
            DampTangential(a, normal, tangential);
        }

        if (bMovable)
        {
            DampTangential(b, normal, tangential);
        }
    }

    private static void DampTangential(PhysicsBody body, Vec2 normal, double factor)
    {
        double normalComponent = (body.Velocity.X * normal.X) + (body.Velocity.Y * normal.Y);
        double tangentX = body.Velocity.X - (normalComponent * normal.X);
        double tangentY = body.Velocity.Y - (normalComponent * normal.Y);
        body.Velocity = new Vec2((tangentX * factor) + (normalComponent * normal.X),
                                 (tangentY * factor) + (normalComponent * normal.Y));
    }

    private void UpdateSleep(double h)
    {
        double threshold = Math.Max(0d, _settings.SleepSpeed);
        double delay = Math.Max(0d, _settings.SleepDelay);

        for (int i = 0; i < _ordered.Count; i++)
        {
            var state = _ordered[i];
            var body = state.Body;

            if (body.IsGrabbed || body.IsSnapped)
            {
                state.SleepTimer = 0d;
                continue;
            }

            if (body.IsSleeping)
            {
                continue;
            }

            if (body.Velocity.Length <= threshold)
            {
                state.SleepTimer += h;
                if (state.SleepTimer >= delay)
                {
                    body.IsSleeping = true;
                    body.Velocity = Vec2.Zero;
                }
            }
            else
            {
                state.SleepTimer = 0d;
            }
        }
    }

    /// <summary>
    /// 吸附：默认只认 <see cref="SetSnapTargets"/> 传入的**真实卡位**。
    /// 判据是「不吸是允许的，吸错不允许」：
    ///   ① 速度 &gt; SleepSpeed ⇒ 不吸；
    ///   ② 槽表非空 ⇒ 在槽表里找距离 ≤ SnapDistance 且**未被其他刚体占用**的最近槽；
    ///      最近槽被占用时顺延到次近；都不满足 ⇒ 不吸、就地保留；
    ///   ③ 槽表为空 ⇒ 不吸（除非 <see cref="PhysicsSettings.UseGridSnapFallback"/> 显式打开，
    ///      此时退回「边界左上角 + 卡自身宽高」的规则网格）。
    /// </summary>
    private void TrySnap()
    {
        double snapDistance = _settings.SnapDistance;
        if (snapDistance <= 0d)
        {
            return;
        }

        var bounds = _settings.Bounds;
        bool gridFallback = _settings.UseGridSnapFallback && bounds.Width > 0d && bounds.Height > 0d;
        if (_snapTargets.Count == 0 && !gridFallback)
        {
            return;
        }

        double threshold = Math.Max(0d, _settings.SleepSpeed);

        for (int i = 0; i < _ordered.Count; i++)
        {
            var state = _ordered[i];
            var body = state.Body;

            if (body.IsSnapped || body.IsGrabbed || body.Size.X <= 0d || body.Size.Y <= 0d)
            {
                continue;
            }

            if (body.Velocity.Length > threshold)
            {
                continue;
            }

            if (!TryFindSnapSlot(body, snapDistance, gridFallback, out double slotX, out double slotY))
            {
                continue;
            }

            body.Position = new Vec2(slotX, slotY);
            body.Velocity = Vec2.Zero;
            body.IsSleeping = true;
            body.IsSnapped = true;
            state.SleepTimer = 0d;
        }
    }

    /// <summary>
    /// 选槽：优先真实槽表（跳过被占用的，取最近），无槽表且允许兜底时才用网格。
    /// </summary>
    private bool TryFindSnapSlot(PhysicsBody body, double snapDistance, bool gridFallback, out double slotX, out double slotY)
    {
        slotX = 0d;
        slotY = 0d;

        if (_snapTargets.Count > 0)
        {
            return TryFindNearestFreeTarget(body, snapDistance, out slotX, out slotY);
        }

        var bounds = _settings.Bounds;
        double cellWidth = body.Size.X;
        double cellHeight = body.Size.Y;
        double maxX = Math.Max(bounds.X, bounds.Right - cellWidth);
        double maxY = Math.Max(bounds.Y, bounds.Bottom - cellHeight);

        double candidateX = NearestSlot(body.Position.X, bounds.X, cellWidth, maxX);
        double candidateY = NearestSlot(body.Position.Y, bounds.Y, cellHeight, maxY);

        double deltaX = candidateX - body.Position.X;
        double deltaY = candidateY - body.Position.Y;
        if (gridFallback && Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY)) <= snapDistance)
        {
            slotX = candidateX;
            slotY = candidateY;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 真实槽表中找最近的空闲槽：距离超过 SnapDistance 或已被其他刚体占用的跳过；
    /// 同距离取槽表顺序靠前者（保证确定性）。
    /// </summary>
    private bool TryFindNearestFreeTarget(PhysicsBody body, double snapDistance, out double slotX, out double slotY)
    {
        slotX = 0d;
        slotY = 0d;
        bool found = false;
        double bestDistance = double.MaxValue;

        for (int i = 0; i < _snapTargets.Count; i++)
        {
            var slot = _snapTargets[i];
            double deltaX = slot.X - body.Position.X;
            double deltaY = slot.Y - body.Position.Y;
            double distance = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY));

            if (distance > snapDistance || distance >= bestDistance)
            {
                continue;
            }

            if (IsSlotOccupied(slot, body))
            {
                continue;
            }

            bestDistance = distance;
            slotX = slot.X;
            slotY = slot.Y;
            found = true;
        }

        return found;
    }

    /// <summary>槽位是否已被其他刚体占用（按 AABB 相交判定，0.5 px 容差滤掉贴边数值噪声）。</summary>
    private bool IsSlotOccupied(Rect slot, PhysicsBody self)
    {
        for (int i = 0; i < _ordered.Count; i++)
        {
            var other = _ordered[i].Body;
            if (ReferenceEquals(other, self))
            {
                continue;
            }

            double overlapX = Math.Min(slot.Right, other.Position.X + other.Size.X) - Math.Max(slot.X, other.Position.X);
            double overlapY = Math.Min(slot.Bottom, other.Position.Y + other.Size.Y) - Math.Max(slot.Y, other.Position.Y);
            if (overlapX > 0.5d && overlapY > 0.5d)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 最近槽位：均匀网格（origin + k·cell）与贴边槽（limit）取更近者。
    /// 贴边槽保证「尺寸不整除边界」时，贴底/贴右的静止体也能吸附到位。
    /// </summary>
    private static double NearestSlot(double position, double origin, double cell, double limit)
    {
        double snapped = origin + (Math.Round((position - origin) / cell) * cell);
        snapped = Math.Clamp(snapped, origin, limit);
        return Math.Abs(limit - position) < Math.Abs(snapped - position) ? limit : snapped;
    }

    private static void Wake(BodyState state)
    {
        if (state.Body.IsSnapped)
        {
            return;
        }

        state.Body.IsSleeping = false;
        state.SleepTimer = 0d;
    }

    private Vec2 ClampInside(Vec2 position, Vec2 size)
    {
        var bounds = _settings.Bounds;
        if (bounds.Width <= 0d || bounds.Height <= 0d)
        {
            return position;
        }

        double maxX = Math.Max(bounds.X, bounds.Right - size.X);
        double maxY = Math.Max(bounds.Y, bounds.Bottom - size.Y);
        return new Vec2(Math.Clamp(position.X, bounds.X, maxX), Math.Clamp(position.Y, bounds.Y, maxY));
    }

    private static double ClampRestitution(double value) => Math.Clamp(value, 0d, 1d);
}
