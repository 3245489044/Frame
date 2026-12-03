@{
    Schema = 'gate-baseline-v1'
    Gate   = 'SurfaceFrameSingleProducer'
    # 判据载体 = 源码结构计数（渲染器内视图构造 / ProvideFor 生产者数 / 快照与 TryFrame 调用点 / 合成票工作身份）。
    # S1-S4 为帧生产者单源；S5-S8 为合成票阶段身份（2026-12-03 复发 R1：裸窗口键跨阶段互判重复）。
    MinChecks = @{ Value = 8; Origin = 'Derived'; DueWhen = '' }
}
