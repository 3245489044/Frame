using System;
using System.Collections.Generic;
using System.Linq;
using Modules.Declaration;
using Modules.KeySpace.Diagnostics;

namespace Modules.KeySpace.Contract;

/// <summary>可选的判据子集（适配器/门禁按需启用；缺省 All）。</summary>
[Flags]
public enum KeyContractChecks
{
    None = 0,
    R1 = 1,
    R2 = 2,
    R3 = 4,
    R4 = 8,
    R5 = 16,
    R6 = 32,
    All = R1 | R2 | R3 | R4 | R5 | R6,
}
