@{
    Schema      = 'key-contract-duplicates-v1'
    Description = '键契约收敛基线：Files = 域内自建闭合判据（待 F2 删除）；UnwiredGates = 未登记唤醒点的判据（只降不升，登记后须销账）。'

    Files = @(
        'Projects\Plug\Agent\src\Agent.Core\Engine\Nodes\PortClosureGuard.cs'
        'Projects\Plug\Agent\src\Agent.Axioms\Loops\ImplementationPortIndex.cs'
    )

    UnwiredGates = @(
        'KeySpaceInvariants'
    )
}
