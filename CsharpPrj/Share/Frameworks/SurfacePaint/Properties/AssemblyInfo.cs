#nullable enable
using System.Runtime.CompilerServices;

// P1：SurfacePresentOrder 从 Paint 上提到本工程后仍为 internal（不进 PublicApi 基线），
// 故消费方（载体 FrontEndDriven）与 characterization 测试在此显式授权，不把可见性放大为 public。
// 注：CsharpPrj\Directory.Build.props 设 GenerateAssemblyInfo=false，csproj 的 InternalsVisibleTo 项不生效。
[assembly: InternalsVisibleTo("FrontEndDriven")]
[assembly: InternalsVisibleTo("FrontEndDriven.Tests")]
// 测试专用：SurfaceDeclarationSnapshot.CreateForTests（生产唯一构造器仍为 internal）。
[assembly: InternalsVisibleTo("Conversation.Tests")]
