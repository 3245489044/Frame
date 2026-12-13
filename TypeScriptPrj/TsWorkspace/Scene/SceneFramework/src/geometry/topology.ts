/**
 * 网格拓扑小工具 —— 引擎无关纯计算。
 *
 * 收敛此前散落在 `uv / quality / simplify / simplifyExecute` 四份的边键实现：
 * 无向边用"较小顶点在前"的统一语义，字符串键供 Set/Map 哈希，数值键供简化器快路径。
 */

/** 无向边键（字符串）：两个顶点编号升序拼接，`(a,b)` 与 `(b,a)` 同键。 */
export function edgeKey(a: number, b: number): string {
  return a < b ? `${a}|${b}` : `${b}|${a}`;
}

/** 数值边键的跨度：单网格顶点数须小于该值（本项目单网格几万顶点，足够）。 */
export const EDGE_STRIDE = 67108864;

/** 无向边键（整数）：与 `edgeKey` 同升序语义，数值快路径；键 < 顶点数需小于 `EDGE_STRIDE`。 */
export function edgeKeyNumeric(a: number, b: number): number {
  return a < b ? a * EDGE_STRIDE + b : b * EDGE_STRIDE + a;
}

/** 数值边键还原出较小顶点编号。 */
export function edgeLow(key: number): number {
  return (key - (key % EDGE_STRIDE)) / EDGE_STRIDE;
}

/** 数值边键还原出较大顶点编号。 */
export function edgeHigh(key: number): number {
  return key % EDGE_STRIDE;
}
