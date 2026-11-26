@{
    Schema = 'gate-baseline-v1'
    Gate   = 'TestRunFaceAligned'
    # 判据载体 = 两目录同名 dll 的 SHA256（内容指纹，非 mtime）。
    # 正对照下限（防「运行目录为空 ⇒ 差集为空 ⇒ 假绿」）：运行目录 dll 数不得低于此值。
    # 2026-11-26 实测：flat=270 / run=379 ⇒ 下限取 200。
    MinRunDlls = @{ Value = 200; Origin = 'Derived'; DueWhen = '' }
}
