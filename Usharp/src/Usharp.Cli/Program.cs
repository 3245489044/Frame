using Usharp.Adapters.Observability;
using Usharp.Cli;

// 真实命令行使用独立观测台账：E56 的登记冲突可被消费并反映到退出码；
// 直接调用 UsharpCliCommands.Run 且不注入后端的宿主仍保持原有 Null/US9002 语义。
return UsharpCliCommands.Run(args, Console.Out, obsBackend: new UsharpObservabilityBackend());
