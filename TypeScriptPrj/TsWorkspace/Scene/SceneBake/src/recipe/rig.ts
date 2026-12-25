/**
 * 角色绑定声明（rig）：把骨架骨点表展开成 glTF 可消费的关节段。
 *
 * 这里只做「声明 → 关节表」的纯函数展开，不碰几何。真正的顶点权重计算在
 * `bake/rig/skin.ts`，写端在 `glb/write.ts`。这样同一份 rig 声明既能给
 * 程序化角色用，也能给装配件/外部模型重新绑定用。
 *
 * 坐标约定与 skeleton 一致：Y 向上、+Z 朝前、角色左侧为 −X。
 */

import { SceneBakeError } from "../errors.js";
import type { BoneTable } from "./skeleton.js";
import { isBonePoint, type SkeletonDecl } from "./skeleton.js";

type Point = readonly [number, number, number];

export interface RigDecl {
  /** 绑定配置档；目前只支持 humanoid（由 skeleton 骨点表展开）。 */
  profile?: "humanoid";
  /** 关掉后等价于不写 rig 段（便于批量/预览临时关闭绑定）。 */
  enabled?: boolean;
  /** 每顶点最多影响数（1–4，默认 4）。 */
  maxInfluences?: number;
  /** 距离权重指数（2–8，默认 4）：越大越接近刚性，越小过渡越软。 */
  falloff?: number;
  /** 权重在网格邻接上的平滑迭代次数（0–6，默认 2）。 */
  smoothIterations?: number;
  /** 按材质保持刚性的材质 id：这些材质的网格只取最近一根骨（避免金属件被拉软）。 */
  rigidMaterials?: readonly string[];
  /** 左右侧抑制复核半径（米，默认 0.03）：对侧骨段在跨过中线后先受软屏障惩罚，超出该半径后额外加重。 */
  sideGuard?: number;
}

export interface RigJoint {
  readonly name: string;
  readonly parent: string | null;
  /** 关节在资产空间的绑定姿态位置。 */
  readonly head: Point;
  /** 骨段末端（只用于距离包络权重，不写进 glTF）。 */
  readonly tail: Point;
}

export interface ResolvedRig {
  readonly profile: "humanoid";
  readonly joints: readonly RigJoint[];
  readonly maxInfluences: number;
  readonly falloff: number;
  readonly smoothIterations: number;
  readonly rigidMaterials: readonly string[];
  readonly sideGuard: number;
}

function pointOf(bones: BoneTable, key: string): Point {
  const value = bones[key];
  if (!isBonePoint(value)) {
    throw new SceneBakeError("rig/bone-missing", `rig 展开缺少骨点 ${key}`, { key });
  }
  return [value[0], value[1], value[2]];
}

function add(a: Point, b: Point): Point {
  return [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
}

function sub(a: Point, b: Point): Point {
  return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
}

function scale(a: Point, k: number): Point {
  return [a[0] * k, a[1] * k, a[2] * k];
}

function length(a: Point): number {
  return Math.hypot(a[0], a[1], a[2]);
}

function normalize(a: Point): Point {
  const len = length(a);
  return len > 1e-9 ? [a[0] / len, a[1] / len, a[2] / len] : [0, 0, 0];
}

function lerp(a: Point, b: Point, t: number): Point {
  return [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t];
}

function readNumber(value: unknown, fallback: number, name: string, min: number, max: number): number {
  if (value === undefined) return fallback;
  if (typeof value !== "number" || !Number.isFinite(value) || value < min || value > max) {
    throw new SceneBakeError("rig/invalid", `rig.${name} 必须在 ${min}..${max} 之间: ${String(value)}`, { name, value });
  }
  return value;
}

/**
 * 人形关节表：hips → spine → chest → neck → head，四肢从 chest/hips 分叉。
 *
 * 关节位置全部来自 skeleton 的骨点表，不另写一套尺寸；手/脚/头的末端段是
 * 按身高比例外推的「骨段」，只服务距离包络权重，不改变骨架关节布局。
 */
export function expandHumanoidRig(bones: BoneTable, skeleton: SkeletonDecl): readonly RigJoint[] {
  const height = typeof bones["height"] === "number" ? (bones["height"] as number) : skeleton.height;
  const hip = pointOf(bones, "hip");
  const waist = pointOf(bones, "waist");
  const chest = pointOf(bones, "chest");
  const neck = pointOf(bones, "neck");
  const chin = pointOf(bones, "chin");
  const crown = pointOf(bones, "crown");
  const handLen = height * 0.058;
  const toeLen = height * 0.04;
  // 头关节放在下颌上方一点（颅底），避免绕下巴根转导致整张脸甩出去。
  const headBase = lerp(chin, crown, 0.14);

  const joints: RigJoint[] = [
    { name: "hips", parent: null, head: hip, tail: waist },
    { name: "spine", parent: "hips", head: waist, tail: chest },
    { name: "chest", parent: "spine", head: chest, tail: neck },
    { name: "neck", parent: "chest", head: neck, tail: headBase },
    { name: "head", parent: "neck", head: headBase, tail: crown },
  ];

  for (const side of ["L", "R"] as const) {
    const shoulder = pointOf(bones, `shoulder${side}`);
    const elbow = pointOf(bones, `elbow${side}`);
    const wrist = pointOf(bones, `wrist${side}`);
    const hipSide = pointOf(bones, `hip${side}`);
    const knee = pointOf(bones, `knee${side}`);
    const ankle = pointOf(bones, `ankle${side}`);
    const foot = pointOf(bones, `foot${side}`);

    const handDir = normalize(sub(wrist, elbow));
    const handTail = add(wrist, scale(handDir, handLen));
    const toeTail = add(foot, [0, 0, toeLen]);

    joints.push(
      { name: `clavicle${side}`, parent: "chest", head: neck, tail: shoulder },
      { name: `upperarm${side}`, parent: `clavicle${side}`, head: shoulder, tail: elbow },
      { name: `forearm${side}`, parent: `upperarm${side}`, head: elbow, tail: wrist },
      { name: `hand${side}`, parent: `forearm${side}`, head: wrist, tail: handTail },
      { name: `thigh${side}`, parent: "hips", head: hipSide, tail: knee },
      { name: `shin${side}`, parent: `thigh${side}`, head: knee, tail: ankle },
      { name: `foot${side}`, parent: `shin${side}`, head: ankle, tail: foot },
      { name: `toe${side}`, parent: `foot${side}`, head: foot, tail: toeTail },
    );
  }

  return joints;
}

export function expandRig(decl: RigDecl | undefined, bones: BoneTable | undefined, skeleton: SkeletonDecl | undefined): ResolvedRig | undefined {
  if (decl === undefined) return undefined;
  if (!decl || typeof decl !== "object" || Array.isArray(decl)) {
    throw new SceneBakeError("rig/invalid", "rig 段必须是对象", { decl });
  }
  if (decl.enabled === false) return undefined;
  const profile = decl.profile ?? "humanoid";
  if (profile !== "humanoid") {
    throw new SceneBakeError("rig/profile-unsupported", `不支持的 rig profile: ${String(profile)}（可用: humanoid）`, {
      profile,
    });
  }
  if (!bones || !skeleton) {
    throw new SceneBakeError("rig/skeleton-missing", "rig 需要同时声明 skeleton（关节位置来自骨点表）", { profile });
  }
  const rawRigid = decl.rigidMaterials;
  const rigidMaterials = rawRigid === undefined
    ? []
    : Array.isArray(rawRigid) && rawRigid.every((item) => typeof item === "string")
      ? [...rawRigid]
      : (() => {
          throw new SceneBakeError("rig/invalid", "rig.rigidMaterials 必须是字符串数组", { rigidMaterials: rawRigid });
        })();

  return {
    profile,
    joints: expandHumanoidRig(bones, skeleton),
    maxInfluences: Math.round(readNumber(decl.maxInfluences, 4, "maxInfluences", 1, 4)),
    falloff: readNumber(decl.falloff, 4, "falloff", 2, 8),
    smoothIterations: Math.round(readNumber(decl.smoothIterations, 2, "smoothIterations", 0, 6)),
    rigidMaterials,
    sideGuard: readNumber(decl.sideGuard, 0.03, "sideGuard", 0, 0.2),
  };
}