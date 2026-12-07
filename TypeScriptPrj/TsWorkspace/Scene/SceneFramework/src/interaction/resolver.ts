import type { FocusResult, FocusStatus, InteractionEntry, InteractionPoint, InteractionSpec, InteractionView } from "./types.js";

/**
 * 每帧选出一个"当前交互目标"。
 *
 * 规则：
 * 1. 只考虑 enabled 且站到 anchor 的 radius 内的条目；
 * 2. 能动手的（ready）永远压过只能提示的（blocked），避免"站在撤离圈里
 *    却因为旁边有个背对的箱子而撤不了"；
 * 3. 同为 ready 时，priority 大者优先，再按距离近者优先。
 */
export function resolveFocus<P>(
  entries: readonly InteractionEntry<P>[],
  view: InteractionView,
): FocusResult<P> | null {
  let best: FocusResult<P> | null = null;

  for (const entry of entries) {
    const spec = entry.spec;
    if (!spec.enabled) continue;

    const distance = horizontalDistance(view, spec.anchor);
    if (distance > spec.radius) continue;

    const status = evaluate(spec, view);
    const candidate: FocusResult<P> = { entry, status, distance };
    if (!best || outranks(candidate, best)) best = candidate;
  }

  return best;
}

function evaluate(spec: InteractionSpec, view: InteractionView): FocusStatus {
  const { focus, facingDot, aimDistance } = spec;
  // 视线优先：隔着墙时提示"被挡住"，比提示"看向"更准确。
  // 门这类目标会把自己挡在射线上，用 requiresLineOfSight=false 明示跳过。
  if (spec.requiresLineOfSight !== false && !view.canSee(focus)) return "blocked-los";

  const dx = focus.x - view.x;
  const dz = focus.z - view.z;
  const focusDistance = Math.hypot(dx, dz);
  if (focusDistance > aimDistance) return "blocked-facing";

  // 与目标重合时没有"指向"，不能因距离为零绕过朝向检查。
  if (focusDistance <= 0.001) return "blocked-facing";

  const aimLength = Math.hypot(view.aimX, view.aimZ);
  if (aimLength <= 0.001) return "blocked-facing";

  const dot = (dx * view.aimX + dz * view.aimZ) / (focusDistance * aimLength);
  return dot >= facingDot ? "ready" : "blocked-facing";
}

function outranks<P>(a: FocusResult<P>, b: FocusResult<P>): boolean {
  const aReady = a.status === "ready";
  const bReady = b.status === "ready";
  if (aReady !== bReady) return aReady;
  if (a.entry.spec.priority !== b.entry.spec.priority) {
    return a.entry.spec.priority > b.entry.spec.priority;
  }
  return a.distance < b.distance;
}

function horizontalDistance(view: InteractionView, point: InteractionPoint): number {
  return Math.hypot(point.x - view.x, point.z - view.z);
}
