/**
 * 材质签名：判断"两个材质在着色上是否完全等价"的纯函数。
 *
 * 为什么需要它：合批的最小分组键是 `(几何, 材质)`。同一个 GLB 被加载 N 次就会产出 N 份
 * 参数完全相同的材质实例，于是同一份几何在 N 个资产实例之间永远凑不到一个 InstancedMesh。
 * 把"参数等价"的材质归一化成同一个实例，合批键才会塌下来——因为参数逐字段相等，
 * 着色器的输入完全一样，像素不会变。
 *
 * 这个文件只负责"签名怎么算"，不碰 THREE：执行层把材质摊平成 `MaterialSignatureInput`
 * 再交给 `signatureOf`，两边都能单测。
 */

import { sortedKeys } from "../core/collection.js";

/** 材质的可比较字段；执行层负责从真实材质里取值。 */
export interface MaterialSignatureInput {
  /** 材质类名（`MeshStandardMaterial` / `MeshPhongMaterial` …）。 */
  readonly type: string;
  readonly color?: string;
  readonly emissive?: string;
  readonly emissiveIntensity?: number;
  readonly roughness?: number;
  readonly metalness?: number;
  readonly opacity?: number;
  readonly transparent?: boolean;
  readonly alphaTest?: number;
  readonly alphaHash?: boolean;
  readonly side?: number;
  readonly depthWrite?: boolean;
  readonly depthTest?: boolean;
  readonly blending?: number;
  readonly vertexColors?: boolean;
  readonly flatShading?: boolean;
  readonly fog?: boolean;
  readonly toneMapped?: boolean;
  /** 贴图槽 → 贴图 uuid；没接贴图的槽不要放进来。 */
  readonly textures?: Readonly<Record<string, string>>;
  /** `material.defines` 的稳定序列化（键按字典序）。 */
  readonly defines?: string;
  /** 业务侧附加的可比数据（贴图变换、`userData` 里的纯数据字段…），已是稳定序列化。 */
  readonly extra?: string;
}

const NUM = (value: number | undefined, fallback: number): string => {
  const v = value ?? fallback;
  // 统一精度：`0.62` 与 `0.620000004` 这种浮点噪声不应当拆成两个签名。
  return Number.isFinite(v) ? v.toFixed(6) : String(v);
};

/**
 * 算签名。字段顺序固定、数值定点化，因此"两个签名相等"严格等价于"这些字段逐个相等"。
 *
 * 刻意**不**包含的字段：
 * - `name` / `uuid`：名字只用于调试，不进入 shader；
 * - `needsUpdate` / `version`：内部计数器，与着色无关；
 * - `map.matrix`：它影响 UV 采样，属于着色差异，必须由 `textures` 或 `extra` 显式带上。
 */
export function signatureOf(input: MaterialSignatureInput): string {
  const textures = input.textures ?? {};
  const slots = sortedKeys(textures);
  return [
    input.type,
    input.color ?? "-",
    input.emissive ?? "-",
    NUM(input.emissiveIntensity, 1),
    NUM(input.roughness, 1),
    NUM(input.metalness, 0),
    NUM(input.opacity, 1),
    input.transparent ? "t1" : "t0",
    NUM(input.alphaTest, 0),
    input.alphaHash ? "h1" : "h0",
    `s${input.side ?? 0}`,
    input.depthWrite === false ? "dw0" : "dw1",
    input.depthTest === false ? "dt0" : "dt1",
    `b${input.blending ?? 1}`,
    input.vertexColors ? "v1" : "v0",
    input.flatShading ? "f1" : "f0",
    input.fog === false ? "fog0" : "fog1",
    input.toneMapped === false ? "tm0" : "tm1",
    slots.map((slot) => `${slot}:${textures[slot]}`).join(","),
    input.defines ?? "",
    input.extra ?? "",
  ].join("|");
}
