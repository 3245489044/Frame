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
  const abduct = abductionDeg * RAD;
  const fore = (abductionDeg - elbowBendDeg) * RAD;
  const shoulderX = shoulderHalf;
  const elbowX = shoulderX + upperArmLen * Math.sin(abduct);
  const elbowY = shoulderY - upperArmLen * Math.cos(abduct);
  const wristX = elbowX + forearmLen * Math.sin(fore);
  const wristY = elbowY - forearmLen * Math.cos(fore);

  const headZ = 0.01;
  const round = (v: number) => Number(v.toFixed(6));

  const bones: Record<string, Bone> = {
    height: round(height),
    headHeight: round(headHeight),
    inseam: round(inseam),
    upperArmLen: round(upperArmLen),
    forearmLen: round(forearmLen),
    footSpread: round(ankleX * 2),

    crown: [0, round(height), 0],
    chin: [0, round(chinY), 0],
    head: [0, round(chinY + headHeight / 2), headZ],
    neck: [0, round(shoulderY), 0.004],
    chest: [0, round(chestY), 0.014],
    waist: [0, round(waistY), 0.01],
    hip: [0, round(hipY), 0],

    shoulderL: [round(-shoulderX), round(shoulderY), 0],
    shoulderR: [round(shoulderX), round(shoulderY), 0],
    elbowL: [round(-elbowX), round(elbowY), 0],
    elbowR: [round(elbowX), round(elbowY), 0],
    wristL: [round(-wristX), round(wristY), 0],
    wristR: [round(wristX), round(wristY), 0],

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
