@{
    Schema = 'gate-baseline-v1'
    Gate   = 'SurfaceFrameSingleProducer'
    # 判据载体 = 源码结构计数（帧生产者单源 / 四类 Surface Purpose / 唯一建票能力 / 类型键准入）。
    # S1-S4 为帧生产者单源；S5-S8 为四阶段 Purpose 与 Id；S9 为唯一 new WorkTicket + 无 public 写面；
    # S10 私有票据代次计数器 = 0；S11 为提交面唯一写点、runtime 唯一实例、消费者零车道依赖；
    # S12 车道代次账按 WorkKey 记账，Compose 准入以 IsTyped 拒绝 Legacy/default。
    MinChecks = @{ Value = 12; Origin = 'Derived'; DueWhen = '' }
}
