/**
 * 声明式要素归属规则（通用）：
 * - `endpoint`：要素端点任一落在组内集合；
 * - `roomIds`：要素挂接集合与组内相交；
 * - `whole`：整栋沿用，不做过滤。
 *
 * 规则表与具体元素类型的映射由调用方声明；本模块只提供判据原语与按规则表过滤。
 */

/** 要素归属判据种类。 */
export type TopologyRuleKind = 'endpoint' | 'roomIds' | 'whole';

/** 端点类要素形状。 */
export interface EndpointElement {
  readonly a: string | null | undefined;
  readonly b: string | null | undefined;
}

/** 挂接成员集合类要素形状。 */
export interface RoomIdsElement {
  readonly roomIds: readonly string[];
}

/** 规则判定上下文。 */
export interface TopologyContext {
  readonly roomSet: ReadonlySet<string>;
}

/** 端点是否落在组内。 */
export function endpointInRoom(roomId: string | null | undefined, ctx: TopologyContext): boolean {
  return roomId !== null && roomId !== undefined && ctx.roomSet.has(roomId);
}

/** 端点类要素归属：两端任一在组内。 */
export function matchesEndpoint(element: EndpointElement, ctx: TopologyContext): boolean {
  return endpointInRoom(element.a, ctx) || endpointInRoom(element.b, ctx);
}

/** 挂接成员集合类要素归属：与组内相交。 */
export function matchesRoomIds(element: RoomIdsElement, ctx: TopologyContext): boolean {
  return element.roomIds.some((id) => ctx.roomSet.has(id));
}

/** 要素归属规则声明。 */
export interface TopologyRule<T, TCtx extends TopologyContext = TopologyContext> {
  readonly kind: TopologyRuleKind;
  readonly match: (element: T, ctx: TCtx) => boolean;
}

/** 按单条规则过滤要素表（保持原顺序）。 */
export function selectByRule<T>(rule: TopologyRule<T>, elements: readonly T[], ctx: TopologyContext): T[] {
  return elements.filter((element) => rule.match(element, ctx));
}