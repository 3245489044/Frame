namespace Physics2D;

/// <summary>
/// 刚体（卡片）。成员面与两路消费方锁定，物理内部状态（睡眠计时、吸附、抓取偏移）
/// 存放在 <see cref="PhysicsWorld"/> 侧，不污染本类型。
/// </summary>
public class PhysicsBody
{
    /// <summary>卡片键（与载体控件键一致）。</summary>
    public int Id;

    /// <summary>左上角位置，像素，Y 向下。</summary>
    public Vec2 Position;

    /// <summary>宽高，像素。</summary>
    public Vec2 Size;

    /// <summary>速度，px/s。</summary>
    public Vec2 Velocity;

    /// <summary>是否被指针抓住（抓取期位置由指针驱动，不参与积分）。</summary>
    public bool IsGrabbed;

    /// <summary>是否睡眠（睡眠体不积分，但可被碰撞/拖拽唤醒）。吸附固定的体同样置为睡眠。</summary>
    public bool IsSleeping;

    public bool IsSnapped { get; internal set; }
}
