// 表面绘制兼容门面已下沉 Share.Frameworks.SurfacePaint（2026-11-09）：
// 平台无关的转发层（SkinPaintEngine/SkinMaterialCatalog/BorderPainter/...）物理位置在 Share，
// 这里以 global using 保持既有调用点不变；新代码请直接 using Share.SurfacePaint / Share.SurfacePaint.Compat。
global using Share.SurfacePaint.Compat;
// 2026-11-09 重构：窗口帧渲染器/视图端口自 Strategy.Refresh.Surface 迁出到独立宿主层。
global using Strategy.SurfaceHosting;
// 2026-11-13：控件描述符契约已上提 Share.SurfacePaint.Hosting（单源，Paint\Kernel 旧声明已删除）。
// 以别名保持既有调用点（含并发任务占用的 SkinDecorator.Attach.cs）不变；新代码请直接 using Share.SurfacePaint.Hosting。
global using ISurfaceDescriptor = Share.SurfacePaint.Hosting.ISurfaceDescriptor;
