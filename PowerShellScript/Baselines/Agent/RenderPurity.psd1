@{
    # ===== 渲染纯度基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RenderPurity.ps1）=====
    # 语义：排版链（Ui/Views/Rendering/**）端口写调用 = 0；Preview.Bind 写点恰 1（唯一装配面 WorkspaceRenderScope）。
    # 写动词封闭集见守卫 $writeVerb；新增写动词须同批改此处说明（禁隐式放行）。
    Schema = 'gate-baseline-v1'
    Gate   = 'RenderPurity'

    MaxViolations = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
}
