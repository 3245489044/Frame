namespace Physics2D;

/// <summary>
/// 求解器参数。默认值即契约取值（两路消费方不传即得同一手感）。
/// 单位：长度 px、速度 px/s、重力 px/s²、时间 s。
/// </summary>
public class PhysicsSettings
{
    /// <summary>重力，默认 (0, 2400) px/s²（Y 向下）。</summary>
    public Vec2 Gravity = new(0d, 2400d);

    /// <summary>法向反弹恢复系数，默认 0.45。</summary>
    public double Restitution = 0.45d;

    /// <summary>线性阻尼，默认 0.15 /s（按 exp(-k·h) 逐子步衰减）。</summary>
    public double LinearDamping = 0.15d;

    /// <summary>睡眠速度阈值，默认 8 px/s。</summary>
    public double SleepSpeed = 8d;

    /// <summary>睡眠判定持续时长，默认 0.35 s。</summary>
    public double SleepDelay = 0.35d;

    /// <summary>物理固定子步长，默认 1/120 s。</summary>
    public double FixedStep = 1d / 120d;

    /// <summary>单帧最多子步数，默认 8（超出时丢弃累加余量，不无限追帧）。</summary>
    public int MaxSubSteps = 8;

    /// <summary>
    /// 世界边界（窗口客户区）。Width/Height 非正时视为"无边界"，跳过边界碰撞与吸附网格。
    /// 默认零矩形：宿主必须显式赋值为客户区，避免误用隐含的窗口尺寸。
    /// </summary>
    public Rect Bounds = new(0d, 0d, 0d, 0d);

    /// <summary>吸附距离，默认 24 px。</summary>
    public double SnapDistance = 24d;

    /// <summary>
    /// 网格吸附兜底开关，默认 **false**（关闭）。
    /// 默认吸附目标只来自 <see cref="PhysicsWorld.SetSnapTargets"/> 的真实卡位；
    /// 打开本开关才会在"没有槽表"时按「边界左上角 + 卡自身宽高」生成规则网格吸附。
    /// 判据：**吸错比不吸更糟** —— 网格与真实布局的 margin/gap 不对齐，
    /// 默认开启会把卡拉到布局里并不存在的位置。
    /// </summary>
    public bool UseGridSnapFallback = false;
}
