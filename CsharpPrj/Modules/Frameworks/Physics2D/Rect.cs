namespace Physics2D;

/// <summary>
/// 轴对齐矩形（左上角 + 宽高，像素，Y 向下）。
/// 仅作为世界边界与 AABB 判定的值类型，不承载任何渲染语义。
/// </summary>
public struct Rect
{
    public double X;
    public double Y;
    public double Width;
    public double Height;

    public Rect(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double Right => X + Width;

    public double Bottom => Y + Height;

    public bool Contains(Vec2 point) =>
        point.X >= X && point.X <= Right && point.Y >= Y && point.Y <= Bottom;

    public override string ToString() => $"[{X:0.###}, {Y:0.###}, {Width:0.###} x {Height:0.###}]";
}
