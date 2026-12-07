/**
 * 骨架层（skeleton）：把「身高、头身比、肩宽、站姿角度」变成全身唯一的坐标来源。
 *
 * 为什么需要它：派生层能让「发盖 = 头宽 × 0.53」互相联动，但联动的前提是**有一个可引用的基准**。
 * 此前配方的 66 个节点各写各的绝对坐标，谁也不知道「膝盖在哪」——于是把腿分开要改 12 处数字，
 * 改身高要改 30 处，而且改完必然有一半失配。骨架层就是把这个基准补上：
 *
 * ```json
 * "skeleton": { "height": 1.756, "headUnits": 7.44, "shoulderWidthRatio": 0.203,
 *   "hipWidthRatio": 0.091, "stance": { "splayDeg": 1.4 }, "arms": { "abductionDeg": 6.9 } }
 * ```
 *
 * 节点里写 `"origin": ["@bone.ankleL.0", "@bone.ankleL.1", "@bone.ankleL.2"]` 就落在脚踝上。
 * 骨点表是**纯函数**：同一份 skeleton 在任何机器上算出同一串数字。
 *
 * 单位：米；角度：度。**所有尺寸字段都是相对 `height` 的比值**（脚前移、肩宽、髋宽也一样），
 * 所以改身高会等比带动全身，不会出现「拉高了但肩宽没变」的橡皮人。
 */

import { SceneBakeError } from "../errors.js";

/** 站姿：两腿相对竖直轴的外展角。0 = 并腿，9–12 = 参考图那种分腿站桩。 */
export interface SkeletonStance {
  /** 两腿外展角（度），正值 = 膝盖与脚踝向外张开。默认 0。 */
  splayDeg?: number;
}

/** 手臂：上臂外展角与肘部弯曲。 */
export interface SkeletonArms {
  /** 上臂外展角（度），0 = 手臂完全贴身。默认 0。 */
  abductionDeg?: number;
  /** 前臂相对上臂回收的角度（度），0 = 小臂与上臂同向。默认 0。 */
  elbowBendDeg?: number;
  /**
   * 持物姿态：只对一侧（side）额外张开上臂/前臂，并把腕点前移。
   *
   * 这是「姿态」而不是「角度」：此前持剑侧只能靠给 `abductionDeg` 加值，
   * 那会把另一侧一起带走，于是「一手抬、一手垂下」永远配不出来。
   */
  carry?: SkeletonCarry;
}

export interface SkeletonCarry {
  /** 哪一侧持物：L 在 −X，R 在 +X。 */
  side: "L" | "R";
  /** 该侧上臂额外外展（度，0..40）。 */
  armOutDeg?: number;
  /** 该侧前臂额外外展（度，0..40）：让手腕张到体侧之外。 */
  forearmOutDeg?: number;
  /** 腕点前移（米，0..0.3）：握持时手在身体前方。 */
  wristForward?: number;
  /** 该侧腕点下落（米，0..0.3）：握持高度比自然下垂的手更高时用负值。 */
  wristDrop?: number;
}

/** 低头：头（含发）绕颈点前倾。骨点跟着转，材质朝向由落点 rot 一起转。 */
export interface SkeletonHead {
  /** 前倾角（度，−30..30）：正 = 低头。 */
  pitchDeg?: number;
}

/**
 * 剪影目标：把「参考图量出来的逐段宽度」写进配方，成为烘焙门禁的判据。
 *
 * 字段是函数模型的采样，不是像素统计：`band` 是归一化高度区间，`span` 是该段平均
 * 行跨度（单位 = 身高），`parts` 只用于归因提示（哪些件负责这一段）。
 */
export interface SilhouetteBandDecl {
  /** 归一化高度区间 `[t0, t1]`（0 = 头顶，1 = 底座上沿）。 */
  readonly band: readonly [number, number];
  /** 该段的平均行跨度（身高单位）。 */
  readonly span: number;
  /** 归因：这一段主要由哪些节点负责（只进诊断，不参与计算）。 */
  readonly parts?: readonly string[];
}

export interface SilhouetteDecl {
  readonly bands: readonly SilhouetteBandDecl[];
  /** 允许偏差（身高单位，默认 0.03）。 */
  readonly tolerance?: number;
  /** 目标来源（文件名/说明），进报告用。 */
  readonly source?: string;
  /**
   * 比对时把模型绕竖直轴转多少度（默认 0 = 正视投影）。
   *
   * 参考图常常不是正交正视（本角色是 3/4 侧身，约 28°）。用 0° 比对会把「视角差」
   * 老老实实算成「我们太窄」，于是剪影门禁一直在惩罚一个并不存在的毛病。这个字段
   * 把视角对齐变成配方里一个可复现的数，门禁与命令行工具按同一个角度出数。
   */
  readonly yawDeg?: number;
}

/** 展开后的剪影目标：区间中点与容差，供门禁直接比对。 */
export interface SilhouetteTargets {
  readonly bands: readonly { readonly t: number; readonly t0: number; readonly t1: number; readonly span: number; readonly parts?: readonly string[] }[];
  readonly tolerance: number;
  readonly source: string;
  readonly yawDeg: number;
}

export interface SkeletonDecl {
  /** 头顶高度（米）。全身所有比例都按它缩放。 */
  height: number;
  /** 身高等于几个头高。7.44 ≈ 参考图；7.0 = 更矮壮的英雄比例。 */
  headUnits?: number;
  /** 两肩关节点之间的距离 / 身高。默认 0.203。 */
  shoulderWidthRatio?: number;
  /** 两髋关节点之间的距离 / 身高。默认 0.091。 */
  hipWidthRatio?: number;
  /** 膝高 / 身高。默认 0.376。 */
  kneeRatio?: number;
  /** 踝高 / 身高。默认 0.060。 */
  ankleRatio?: number;
  /** 胯点（大腿根）/ 身高。默认 0.541。 */
  crotchRatio?: number;
  /** 腰线 / 身高。默认 0.604。 */
  waistRatio?: number;
  /** 胸最厚处 / 身高。默认 0.740。 */
  chestRatio?: number;
  /** 肩线 / 身高。默认 0.818。 */
  shoulderRatio?: number;
  /** 上臂长 / 身高。默认 0.170。 */
  upperArmRatio?: number;
  /** 前臂长 / 身高。默认 0.152。 */
  forearmRatio?: number;
  /** 脚掌中心相对踝点的前移量 / 身高。默认 0.034。 */
  footForwardRatio?: number;
  stance?: SkeletonStance;
  arms?: SkeletonArms;
  head?: SkeletonHead;
  /** 剪影目标（函数模型的分段采样）；缺省则门禁跳过剪影比对。 */
  silhouette?: SilhouetteDecl;
}

const DEFAULTS = {
  headUnits: 7.44,
  shoulderWidthRatio: 0.203,
  hipWidthRatio: 0.091,
  kneeRatio: 0.376,
  ankleRatio: 0.06,
  crotchRatio: 0.541,
  waistRatio: 0.604,
  chestRatio: 0.74,
  shoulderRatio: 0.818,
  upperArmRatio: 0.17,
  forearmRatio: 0.152,
  footForwardRatio: 0.034,
} as const;

type Bone = number | readonly number[];

export interface BoneTable {
  readonly [key: string]: Bone;
}

function readRatio(value: number | undefined, fallback: number, name: string): number {
  const v = value === undefined ? fallback : value;
  if (!Number.isFinite(v) || v <= 0) {
    throw new SceneBakeError("skeleton/invalid", `skeleton.${name} 必须是正数: ${String(value)}`, { name, value });
  }
  return v;
}

function readAngle(value: number | undefined, fallback: number, name: string): number {
  const v = value === undefined ? fallback : value;
  if (!Number.isFinite(v) || v < -89 || v > 89) {
    throw new SceneBakeError(
      "skeleton/angle-out-of-range",
      `skeleton.${name} 必须在 −89..89 度之间: ${String(value)}`,
      { name, value },
    );
  }
  return v;
}

const RAD = Math.PI / 180;

/**
 * 展开骨架 → 骨点表。
 *
 * 表的键名是契约的一部分（配方靠 `@bone.<key>` 引用），所以只增不改：
 * - 标量：`height` / `headHeight` / `inseam` / `upperArmLen` / `forearmLen` / `footSpread`
 * - 点（`[x, y, z]`）：`crown` / `chin` / `head` / `neck` / `chest` / `waist` / `hip`
 *   / `shoulder[LR]` / `elbow[LR]` / `wrist[LR]` / `hip[LR]` / `knee[LR]` / `ankle[LR]` / `foot[LR]`
 *
 * 坐标约定与配方一致：**左侧为 −X**（`footL` 落在负 x）。
 */
export function expandSkeleton(decl: SkeletonDecl): BoneTable {
  if (!decl || typeof decl !== "object") {
    throw new SceneBakeError("skeleton/invalid", "skeleton 段必须是对象", { decl });
  }
  const height = decl.height;
  if (!Number.isFinite(height) || height <= 0) {
    throw new SceneBakeError("skeleton/invalid", `skeleton.height 必须是正数: ${String(height)}`, { height });
  }

  const headUnits = readRatio(decl.headUnits, DEFAULTS.headUnits, "headUnits");
  const shoulderWidth = height * readRatio(decl.shoulderWidthRatio, DEFAULTS.shoulderWidthRatio, "shoulderWidthRatio");
  const hipWidth = height * readRatio(decl.hipWidthRatio, DEFAULTS.hipWidthRatio, "hipWidthRatio");
  const kneeRatio = readRatio(decl.kneeRatio, DEFAULTS.kneeRatio, "kneeRatio");
  const ankleRatio = readRatio(decl.ankleRatio, DEFAULTS.ankleRatio, "ankleRatio");
  const crotchRatio = readRatio(decl.crotchRatio, DEFAULTS.crotchRatio, "crotchRatio");
  const waistRatio = readRatio(decl.waistRatio, DEFAULTS.waistRatio, "waistRatio");
  const chestRatio = readRatio(decl.chestRatio, DEFAULTS.chestRatio, "chestRatio");
  const shoulderRatio = readRatio(decl.shoulderRatio, DEFAULTS.shoulderRatio, "shoulderRatio");
  const upperArmRatio = readRatio(decl.upperArmRatio, DEFAULTS.upperArmRatio, "upperArmRatio");
  const forearmRatio = readRatio(decl.forearmRatio, DEFAULTS.forearmRatio, "forearmRatio");
  const footForward = height * readRatio(decl.footForwardRatio, DEFAULTS.footForwardRatio, "footForwardRatio");

  const splayDeg = readAngle(decl.stance?.splayDeg, 0, "stance.splayDeg");
  const abductionDeg = readAngle(decl.arms?.abductionDeg, 0, "arms.abductionDeg");
  const elbowBendDeg = readAngle(decl.arms?.elbowBendDeg, 0, "arms.elbowBendDeg");

  const headHeight = height / headUnits;
  const chinY = height - headHeight;
  const shoulderY = height * shoulderRatio;
  const chestY = height * chestRatio;
  const waistY = height * waistRatio;
  const hipY = height * crotchRatio;
  const kneeY = height * kneeRatio;
  const ankleY = height * ankleRatio;

  // 上下顺序错了，后面的腿/臂公式会算出反折的关节（膝盖高过胯）。
  // 一次判完，报错里带上实际值，省掉「为什么腿是扭的」这类排查。
  const ladder: [string, number][] = [
    ["ankle", ankleY],
    ["knee", kneeY],
    ["hip", hipY],
    ["waist", waistY],
    ["chest", chestY],
    ["shoulder", shoulderY],
    ["chin", chinY],
  ];
  for (let i = 1; i < ladder.length; i++) {
    if (!(ladder[i - 1][1] < ladder[i][1])) {
      throw new SceneBakeError(
        "skeleton/order",
        `骨架高度顺序错误：${ladder[i - 1][0]}=${ladder[i - 1][1].toFixed(4)} 必须低于 ${ladder[i][0]}=${ladder[i][1].toFixed(4)}`,
        { ladder: ladder.map(([name, y]) => ({ name, y })) },
      );
    }
  }

  const inseam = hipY - ankleY;
  const upperArmLen = height * upperArmRatio;
  const forearmLen = height * forearmRatio;
  const hipHalf = hipWidth / 2;
  const shoulderHalf = shoulderWidth / 2;

  // 腿：从髋点沿外展角向下延伸。用 tan 而不是 sin：外展角是「相对竖直轴」定义的，
  // 用 sin 会把髋到膝的竖直落差算错（角度越大错得越多）。
  const splayTan = Math.tan(splayDeg * RAD);
  const kneeDrop = hipY - kneeY;
  const kneeX = hipHalf + kneeDrop * splayTan;
  const ankleX = hipHalf + inseam * splayTan;

  // 臂：上臂按外展角张开；前臂再回收 elbowBend，所以小臂比大臂更接近竖直。
  const round = (v: number) => Number(v.toFixed(6));
  // 持物侧（carry）只改那一侧：多张一点、腕点前移/下落，另一侧保持原样。
  // 持物侧（carry）只改那一侧：多张一点、腕点前移/下落，另一侧保持原样。
  const abduct = abductionDeg * RAD;
  const fore = (abductionDeg - elbowBendDeg) * RAD;
  const carry = decl.arms?.carry;
  const clampDeg = (value: number | undefined, fallback: number): number =>
    Math.min(40, Math.max(0, value === undefined ? fallback : value)) * RAD;
  const carryArm = clampDeg(carry?.armOutDeg, 0);
  const carryFore = clampDeg(carry?.forearmOutDeg, 0);
  const carryForward = Math.min(0.3, Math.max(-0.05, carry?.wristForward ?? 0));
  const carryDrop = Math.min(0.3, Math.max(-0.3, carry?.wristDrop ?? 0));
  const shoulderX = shoulderHalf;

  const armOf = (sign: 1 | -1, side: "L" | "R") => {
    const carrying = carry?.side === side;
    const ab = carrying ? abduct + carryArm : abduct;
    const fo = carrying ? fore + carryFore : fore;
    const elbowXSide = shoulderHalf + upperArmLen * Math.sin(ab);
    const elbowYSide = shoulderY - upperArmLen * Math.cos(ab);
    const wristXSide = elbowXSide + forearmLen * Math.sin(fo);
    const wristYSide = elbowYSide - forearmLen * Math.cos(fo) + (carrying ? carryDrop : 0);
    return {
      elbow: [sign * round(elbowXSide), round(elbowYSide), 0] as [number, number, number],
      wrist: [
        sign * round(wristXSide),
        round(wristYSide),
        carrying ? round(carryForward) : 0,
      ] as [number, number, number],
    };
  };
  const armL = armOf(-1, "L");
  const armR = armOf(1, "R");

  // 低头：整颗头绕颈点前倾。骨点跟着转，落点的 rot 用 `@bone.headPitch` 转同一个角，
  // 这样「头的位置」与「头的朝向」不会分家。
  const headPitchDeg = Math.min(30, Math.max(-30, decl.head?.pitchDeg ?? 0));
  const pitch = headPitchDeg * RAD;
  const neckPivotY = shoulderY;
  const neckPivotZ = 0.004;
  const pitchPoint = (y: number, z: number): [number, number, number] => {
    const dy = y - neckPivotY;
    const dz = z - neckPivotZ;
    return [
      0,
      round(neckPivotY + dy * Math.cos(pitch) - dz * Math.sin(pitch)),
      round(neckPivotZ + dy * Math.sin(pitch) + dz * Math.cos(pitch)),
    ];
  };

  const headZ = 0.01;

  const bones: Record<string, Bone> = {
    height: round(height),
    headHeight: round(headHeight),
    inseam: round(inseam),
    upperArmLen: round(upperArmLen),
    forearmLen: round(forearmLen),
    footSpread: round(ankleX * 2),
    headPitch: round(pitch),

    crown: pitchPoint(height, headZ),
    chin: pitchPoint(chinY, headZ),
    head: pitchPoint(chinY + headHeight / 2, headZ),
    neck: [0, round(shoulderY), 0.004],
    chest: [0, round(chestY), 0.014],
    waist: [0, round(waistY), 0.01],
    hip: [0, round(hipY), 0],

    shoulderL: [round(-shoulderX), round(shoulderY), 0],
    shoulderR: [round(shoulderX), round(shoulderY), 0],
    elbowL: armL.elbow,
    elbowR: armR.elbow,
    wristL: armL.wrist,
    wristR: armR.wrist,

    hipL: [round(-hipHalf), round(hipY), 0],
    hipR: [round(hipHalf), round(hipY), 0],
    kneeL: [round(-kneeX), round(kneeY), 0],
    kneeR: [round(kneeX), round(kneeY), 0],
    ankleL: [round(-ankleX), round(ankleY), 0],
    ankleR: [round(ankleX), round(ankleY), 0],
    footL: [round(-ankleX), round(ankleY), round(footForward)],
    footR: [round(ankleX), round(ankleY), round(footForward)],
  };

  return bones;
}

/** 骨点表里「点」的键（用于校验：点必须是 3 个数）。 */
export function isBonePoint(value: Bone): value is readonly [number, number, number] {
  return Array.isArray(value) && value.length === 3;
}

/**
 * 剪影目标 → 门禁可比对的采样表。
 *
 * 目标不是「一张参考图的像素」，而是**函数模型的分段均值**：段区间 + 段内平均跨度。
 * 校验在装载期一次做完（区间递增、落在 [0,1]、跨度为正），这样烘焙期不必再判一次；
 * 判据缺省 0.03（身高的 3%），够严到能看出「宽窄层级放反」，也够松到不被分缝细节推翻。
 */
export function expandSilhouette(decl: SilhouetteDecl | undefined): SilhouetteTargets | undefined {
  if (!decl) return undefined;
  if (!Array.isArray(decl.bands) || decl.bands.length === 0) {
    throw new SceneBakeError("skeleton/silhouette-invalid", "skeleton.silhouette.bands 必须是非空数组", { decl });
  }
  const bands = decl.bands.map((band, index) => {
    const range = band.band;
    if (!Array.isArray(range) || range.length !== 2) {
      throw new SceneBakeError("skeleton/silhouette-invalid", `silhouette.bands[${index}].band 必须是 [t0,t1]`, {
        band,
      });
    }
    const t0 = Number(range[0]);
    const t1 = Number(range[1]);
    if (!Number.isFinite(t0) || !Number.isFinite(t1) || t0 < 0 || t1 > 1 || !(t1 > t0)) {
      throw new SceneBakeError(
        "skeleton/silhouette-invalid",
        `silhouette.bands[${index}].band 必须满足 0 ≤ t0 < t1 ≤ 1，实际: [${t0}, ${t1}]`,
        { band },
      );
    }
    const span = Number(band.span);
    if (!Number.isFinite(span) || span <= 0) {
      throw new SceneBakeError("skeleton/silhouette-invalid", `silhouette.bands[${index}].span 必须是正数`, { band });
    }
    return {
      t: (t0 + t1) / 2,
      t0,
      t1,
      span,
      ...(band.parts ? { parts: [...band.parts] } : {}),
    };
  });
  for (let index = 1; index < bands.length; index++) {
    if (!(bands[index]!.t0 >= bands[index - 1]!.t1 - 1e-6)) {
      throw new SceneBakeError(
        "skeleton/silhouette-invalid",
        `silhouette.bands 必须按高度递增且不重叠：第 ${index - 1} 段 [${bands[index - 1]!.t0}, ${bands[index - 1]!.t1}] 与第 ${index} 段 [${bands[index]!.t0}, ${bands[index]!.t1}] 相交`,
        { previous: bands[index - 1], next: bands[index] },
      );
    }
  }
  const tolerance = decl.tolerance === undefined ? 0.03 : Number(decl.tolerance);
  if (!Number.isFinite(tolerance) || tolerance <= 0 || tolerance > 0.2) {
    throw new SceneBakeError("skeleton/silhouette-invalid", `silhouette.tolerance 必须在 (0, 0.2]，实际: ${String(decl.tolerance)}`, {
      tolerance: decl.tolerance,
    });
  }
  const yawDeg = decl.yawDeg === undefined ? 0 : Number(decl.yawDeg);
  if (!Number.isFinite(yawDeg) || Math.abs(yawDeg) > 180) {
    throw new SceneBakeError("skeleton/silhouette-invalid", `silhouette.yawDeg 必须是 [-180,180]，实际: ${String(decl.yawDeg)}`, {
      yawDeg: decl.yawDeg,
    });
  }
  return { bands, tolerance, source: decl.source ?? "skeleton.silhouette", yawDeg };
}
