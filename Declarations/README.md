# Frame/Declarations（声明元结构）

两个不同域的清单，禁混写：

| 文件 | 域 | 内容 | 消费方 |
|---|---|---|---|
| `declaration-roots.json` | **跨仓根**（在哪） | roots[] = `{id, owner, kinds, path, layout, roles}` + `planned[]` + `frozen[]` | 门禁取数面、`Generate-DeclaredBundle.ps1` 缺省根、运行期实例装载 |
| `<configRoot>/declaration-layout.json` | **根内布局**（怎么命名） | roles[] = 目录 → 逻辑名（`role-basename` / `full-path`） | `Usharp.Semantics.Compilation.DeclarationLayout` |

纪律：

- 门禁脚本内不得出现 `Projects\Plug\Agent\Config` 字面量；一律经 `Check-DeclarationRoots` 同源的根解析（判据 C3）。
- `planned[]` 中的根尚未落地（当前：`base`），门禁不计其判据力；落地时移入 `roots[]` 并销账。
- 本目录不是 Usharp 编译闭包的一部分（`DeclarationLayout` 的 roles 未登记 `base` 前，`base/*.ushar` 不参与编译）。
