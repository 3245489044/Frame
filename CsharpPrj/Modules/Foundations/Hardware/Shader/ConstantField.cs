namespace Modules.Hardware.Shader;

/// <summary>常量缓冲/结构体中的一个字段。<paramref name="Name"/> 同时是 HLSL 成员名与 CPU 写值键。</summary>
public sealed record ConstantField(string Name, HlslType Type);
