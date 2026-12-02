@{
    # T4 KindLiteralSingle 棘轮基线：只降不升（02 §10 / §15-V4）。
    # 复算：Projects\Plug\Agent\src 下 *.cs（排除 obj/bin）中 `DataKinds.` 的出现次数。
    Schema = 'datakind-literals-v1'
    Counts = @{
        DataKindsRefs = @{ Value = 196 }
    }
}
