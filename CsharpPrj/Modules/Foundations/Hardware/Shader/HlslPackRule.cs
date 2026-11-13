namespace Modules.Hardware.Shader;

/// <summary>打包规则：常量缓冲（16 字节寄存器）与结构化缓冲（自然对齐）互不相同。</summary>
public enum HlslPackRule
{
    /// <summary>D3D 常量缓冲：成员不得跨越 16 字节边界，总大小向上取整到 16 的倍数。</summary>
    ConstantBuffer,

    /// <summary>结构化缓冲元素：按成员自身对齐顺序排列，总大小按最大对齐向上取整。</summary>
    Structured,
}
