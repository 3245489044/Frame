using System.Text;

namespace Modules.Hardware.Shader;

/// <summary>
/// 着色器文本的一段，带来源标记。<paramref name="Origin"/> 会以 <c>#line</c> 注入 HLSL，
/// 使 D3DCompiler 的报错行号能落回产生该文本的 C# 文件，而不是伪造的 <c>Shader.hlsl</c>。
/// </summary>
public sealed record ShaderSection(string Origin, int Line, string Text);
