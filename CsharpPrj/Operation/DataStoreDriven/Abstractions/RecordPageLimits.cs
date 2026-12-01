namespace Operation.DataStoreDriven.Abstractions;

/// <summary>记录读面的有界缺省值（唯一常量面）：调用方未给 Take 时的单页上限。</summary>
public static class RecordPageLimits
{
    /// <summary>缺省单页条数（分页读的默认窗口）。</summary>
    public const int DefaultTake = 100;
}
