using System.Collections.Generic;

namespace Modules.KeySpace.Contract;

/// <summary>
/// 键契约声明（数据，不是代码）：由域侧构造并喂入框架。
/// <para>与 <c>IKeySpaceDeclaration</c>（键值语义）并列：本接口只承载键闭合所需的键与 Owner。</para>
/// </summary>
public interface IKeyContractDeclaration
{
    string Id { get; }

    IReadOnlyList<KeyDefinition> Keys { get; }
}
