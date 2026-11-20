// 计算内核（值类型/IR/VM/编解码/诊断码）单一实现位于 Plate.ComputeCore（BCL-only）。
// 编译器侧（本工程）只保留解析/降级/分析/清单；类型面经全局 using 引入，避免逐文件重复。
global using Plate.ComputeCore;
