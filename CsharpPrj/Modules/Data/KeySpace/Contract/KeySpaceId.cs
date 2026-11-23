namespace Modules.KeySpace.Contract;

/// <summary>
/// 受管键空间（六类）。
/// <para>新增空间 = 加枚举值 + 声明侧给值；闭合判据不得按空间分支。</para>
/// </summary>
public enum KeySpaceId
{
    FunctionName,
    PortName,
    RouteKey,
    CommandId,
    TemplateKey,
    RegionKey,
}
