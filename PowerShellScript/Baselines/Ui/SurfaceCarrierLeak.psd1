@{
    # 载体泄漏基线（SingleSource 棘轮；守卫 = Environment\CentralTest\Tools\Gate\Ui\Surface\Check-NoCarrierLeak.ps1）
    # 语义：SurfacePaint 存量目录允许 System.Drawing；**新增目录未登记 ⇒ 判红**（只降不升）。
    # 帧执行新路径不受本基线豁免：FramePlan\Rasterizers\Gdi\ 之外一律 0。
    Schema    = 'surface-carrier-leak-v1'
    Gate      = 'NoCarrierLeak'
    AllowDirs = @(
        '.'
        'Ambient'
        'Appearance'
        'Compat'
        'Cpu'
        'Diagnostics'
        'Engine'
        'Geometry'
        'Hosting'
        'Materials'
        'Properties'
        'Raster'
    )
}
