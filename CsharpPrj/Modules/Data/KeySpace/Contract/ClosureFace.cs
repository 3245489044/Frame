namespace Modules.KeySpace.Contract;

/// <summary>闭合的四个面（判定顺序固定：Declared → Implemented → Rendered → Verified）。</summary>
public enum ClosureFace
{
    Declared,
    Implemented,
    Rendered,
    Verified,
}
