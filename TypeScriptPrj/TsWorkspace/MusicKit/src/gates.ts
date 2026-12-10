/**
 * 门禁：单件合法但放在一起会出事的那一类问题。
 *
 * 这些规则全部来自实际会踩的坑：
 * - 空轨（写了 pattern 但全是 prob 未命中）→ 运行时"没声音"最难查；
 * - 循环点台阶 → 每圈一次的"咔"；
 * - 直流偏移 → 总线限幅器被推歪、ducking 阈值误触发；
 * - 层间响度差太大 → 一开打就只剩鼓；
 * - 亮度不足 → 低频糊成一团，听起来像嗡鸣。
 */

import type { MusicTrack, RenderResult } from "./types.js";

export type GateLevel = "fail" | "warn";

export interface MusicGateIssue {
  level: GateLevel;
  code: string;
  track: string;
  stem?: string;
  message: string;
}

const SILENT_DB = -60;
// 层是在浮点里相加、最后在总线上统一归一的，所以单个 stem 接近 0dBFS 不会削波；
// 只有真正溢出（> -0.1dB）才是问题，"层间谁盖谁"由 stem-balance 负责。
const HOT_DB = -0.1;
const MAX_EDGE_JUMP = 0.08;
const MAX_DC = 2e-3;
// 打击层天生"峰值高、RMS 低"，所以层间 RMS 差给到 12dB 才算异常；
// 6dB 会把正常的鼓+铺底组合判成失衡。
const MAX_RMS_SPREAD_DB = 12;
// 只把 60Hz 以下判成轰鸣。零交叉折算的亮度对贝斯层基本等于"基频"，
// 所以这条线只能卡"整层没有可听内容"的次低频；定在 110Hz 时 100 首库里
// E1/G1 的正常低音会被整片误报（41–63Hz 的基频全中招）。
const MIN_CENTROID_HZ = 60;

export function runMusicGates(track: MusicTrack, result: RenderResult): MusicGateIssue[] {
  const issues: MusicGateIssue[] = [];
  const push = (level: GateLevel, code: string, message: string, stem?: string): void => {
    issues.push({ level, code, track: track.id, stem, message });
  };

  if (track.stems.length === 0) {
    push("fail", "no-stems", "曲目没有任何 stem");
    return issues;
  }

  const entries = Object.entries(result.stats);
  for (const [id, stat] of entries) {
    if (stat.samples === 0) {
      push("fail", "empty-stem", `stem "${id}" 渲染出 0 个样本`, id);
      continue;
    }
    if (stat.peakDb < SILENT_DB) {
      push("fail", "silent-stem", `stem "${id}" 峰值 ${stat.peakDb.toFixed(1)}dB，等于没声音`, id);
    } else if (stat.peakDb > HOT_DB) {
      push("warn", "hot-stem", `stem "${id}" 峰值 ${stat.peakDb.toFixed(2)}dB，留给总线的余量不足`, id);
    }
    if (stat.edgeJump > MAX_EDGE_JUMP) {
      push(
        "fail",
        "loop-edge",
        `stem "${id}" 首尾样本差 ${stat.edgeJump.toFixed(3)}，循环点会有咔哒声`,
        id,
      );
    }
    if (stat.dcOffset > MAX_DC) {
      push("fail", "dc-offset", `stem "${id}" 直流偏移 ${stat.dcOffset.toExponential(2)}`, id);
    }
    if (stat.centroidHz > 0 && stat.centroidHz < MIN_CENTROID_HZ) {
      push(
        "warn",
        "muddy-stem",
        `stem "${id}" 零交叉折算亮度 ${stat.centroidHz.toFixed(0)}Hz，低频可能糊成嗡鸣`,
        id,
      );
    }
  }

  const rmsValues = entries
    .map(([, stat]) => stat.activeRmsDb)
    .filter((db) => Number.isFinite(db) && db > -90);
  if (rmsValues.length > 1) {
    const spread = Math.max(...rmsValues) - Math.min(...rmsValues);
    if (spread > MAX_RMS_SPREAD_DB) {
      push(
        "warn",
        "stem-balance",
        `层间有效响度差 ${spread.toFixed(1)}dB（上限 ${MAX_RMS_SPREAD_DB}dB），混起来会有人被淹没`,
      );
    }
  }

  // 两条 stem 采样完全相同 = 复制粘贴，叠起来只是白送 6dB 增益
  const ids = Object.keys(result.stems);
  for (let i = 0; i < ids.length; i++) {
    for (let j = i + 1; j < ids.length; j++) {
      if (sameSamples(result.stems[ids[i]!]!, result.stems[ids[j]!]!)) {
        push("warn", "duplicate-stem", `stem "${ids[i]}" 与 "${ids[j]}" 内容完全相同`);
      }
    }
  }

  return issues;
}

function sameSamples(a: Float32Array, b: Float32Array): boolean {
  if (a.length !== b.length || a.length === 0) return false;
  const stride = Math.max(1, Math.floor(a.length / 2048));
  for (let i = 0; i < a.length; i += stride) {
    if (Math.abs(a[i]! - b[i]!) > 1e-7) return false;
  }
  return true;
}

export function summarizeGates(issues: readonly MusicGateIssue[]): {
  failed: number;
  warned: number;
} {
  let failed = 0;
  let warned = 0;
  for (const issue of issues) {
    if (issue.level === "fail") failed++;
    else warned++;
  }
  return { failed, warned };
}
