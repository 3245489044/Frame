/**
 * 基面几何层共享类型（C 层）。
 *
 * 从 `geometry.ts` 下沉：截面轮廓、环向谐波、取点档位、宽度轴等类型被 sweep / lathe /
 * panel / 参数读取层共用，集中到一处避免多份定义漂移。
 */

/** 环上取点档位（`sweep` / `lathe` / `panel` 共用同一套语义）：
 * - `angle`：参数角 `u = j/segments` 等分。只对圆才等距，但字节与历史资产一致。
 * - `arc`：弧长均分。对超椭圆、扁椭圆、带褶回转体都成立（`buildArcAngleLut`）。
 * - `chord`：弦长均分。顶点之间连的是弦，曲率大处弦短于弧，采样不足时「等弧长」仍会留宽窄差；
 *   这一档直接解「相邻顶点直线距离相等」（`buildChordAngleLut`）。
 */
export type RingSpacing = "angle" | "arc" | "chord";

/** 截面第二半径（`radii[1]`）的定向轴。 */
export type SweepWidthAxis = "auto" | "x" | "y" | "z";

/**
 * 一个截面系数：常值、与 `radii` 等长的逐站数组，或 `[t, value]` 点列（t∈[0,1] 为沿脊线弧长）。
 */
export type SectionCoefficient = number | readonly number[] | readonly (readonly [number, number])[];

/**
 * 单条环向谐波通道。角度 0° = 第一半径轴（`rx` 方向），90° = 第二半径轴（`ry` 方向）。
 *
 * 幅度分两路：`amplitudeX` 只调制宽轴分量、`amplitudeZ` 只调制厚轴分量。
 * 两路分开是必须的——下巴「两侧收窄」与「前后不塌」是同一站位上的两个独立需求，
 * 合成一个径向乘子会互相拖（收窄 50% 就把前后撑大 50%）。
 */
export interface SectionHarmonic {
  /** 环向波数：1..8，取整。 */
  readonly k: number;
  /** 宽轴分量相对扰动 -0.6..0.6（标量 / 与 radii 等长数组 / `[t, value]` 点列）。 */
  readonly amplitudeX: SectionCoefficient;
  /** 厚轴分量相对扰动 -0.6..0.6。 */
  readonly amplitudeZ: SectionCoefficient;
  /** 相位（度）：波峰所在角度，0 = 宽轴正向。 */
  readonly phase?: SectionCoefficient;
}

/**
 * 截面轮廓（section outline）：把「椭圆截面」升级成可描述的轮廓。
 *
 * 三个参数各管一件事，全部作用在截面平面内，不改脊线：
 * - `power`：超椭圆指数。2 = 椭圆（默认）；2.4–3.2 是「方中带圆」的正区；越大越接近圆角矩形。
 * - `front` / `back`：沿 `ref` 方向正/负侧的半径倍数，做前后不对称（胸挺背平）。
 *   按 `(1+t)/2` 在两侧之间平滑混合（`t` 是截面径向与 `ref` 的夹角余弦），所以侧面不会留一道硬折痕。
 * - `ref`：判定「前」的世界轴，默认 `+z`（角色面朝 +Z 时的胸前方向）。与脊线朝向无关。
 */
export interface SectionOutline {
  readonly power: SectionCoefficient;
  readonly front: SectionCoefficient;
  readonly back: SectionCoefficient;
  readonly ref: "+x" | "-x" | "+y" | "-y" | "+z" | "-z";
  /**
   * 环向谐波：把截面从「一个椭圆」升级成「一条任意闭曲线」。
   * 每条通道在宽/厚两路上各给一个乘子，截面点 = `N·rx·cosθ·w(φ) + B·ry·sinθ·d(φ)`。
   * 于是**每一条通道是一个可沿高度演变的函数**，而不是一个常数。
   */
  readonly harmonics?: readonly SectionHarmonic[];
}

/** 椭圆截面缺省轮廓（power 2 / front 1 / back 1），走历史代码路径逐位不变。 */
export const DEFAULT_SECTION: SectionOutline = { power: 2, front: 1, back: 1, ref: "+z" };

/** 是否是「椭圆、两侧同半径」的平凡截面：是则走历史路径。 */
export function isEllipseSection(section: SectionOutline | undefined): boolean {
  if (section === undefined) return true;
  if (section.harmonics !== undefined && section.harmonics.length > 0) return false;
  return (
    typeof section.power === "number" &&
    typeof section.front === "number" &&
    typeof section.back === "number" &&
    section.power === 2 &&
    section.front === 1 &&
    section.back === 1
  );
}
