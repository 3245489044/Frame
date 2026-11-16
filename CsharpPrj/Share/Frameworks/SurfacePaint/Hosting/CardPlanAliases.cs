// 类型身份搬迁（2026-11-16 A6）：计划类型唯一源 = Card.Contract.Plan。
// 本文件的 global using 别名让既有代码零改动地指向契约层类型；
// 禁止在 Frame 侧重新定义同名类型（第二份计划 = ANTI-DUPLICATED-IMPLEMENTATION）。
global using UiPresentModel = Card.Contract.Plan.UiPresentModel;
global using UiBackdropSource = Card.Contract.Plan.UiBackdropSource;
global using UiAlphaPolicy = Card.Contract.Plan.UiAlphaPolicy;
global using UiSlotRow = Card.Contract.Plan.UiSlotRow;
global using UiSlotPlan = Card.Contract.Plan.UiSlotPlan;
global using UiPipelinePlan = Card.Contract.Plan.UiPipelinePlan;
global using UiRenderPlan = Card.Contract.Plan.UiPlan;
