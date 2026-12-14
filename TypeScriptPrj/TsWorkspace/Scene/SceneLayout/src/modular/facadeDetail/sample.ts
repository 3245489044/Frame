/**
 * 加权不放回抽样：抽中即删；被拒也删，避免在同一个坏锚上打转。
 * 抽样只依赖候选池顺序 + 注入的 rng；对称件由 mirror 给镜像候选。
 */

import type { Candidate, FacadeBand } from "./types.js";

export function sample(
  pool: Candidate[],
  quota: number,
  rng: () => number,
  accept: (candidate: Candidate, band: FacadeBand) => boolean,
  commit: (candidate: Candidate, mirrored?: boolean) => void,
  mirror: (candidate: Candidate) => Candidate | null,
): void {
  const remaining = pool.slice();
  const maxAttempts = remaining.length * 2;
  let taken = 0;
  for (let attempt = 0; attempt < maxAttempts && taken < quota && remaining.length > 0; attempt++) {
    const total = remaining.reduce((sum, entry) => sum + entry.weight, 0);
    if (total <= 0) return;
    let roll = rng() * total;
    let index = remaining.length - 1;
    for (let i = 0; i < remaining.length; i++) {
      roll -= remaining[i]!.weight;
      if (roll <= 0) {
        index = i;
        break;
      }
    }
    const [candidate] = remaining.splice(index, 1);
    if (!candidate) continue;
    if (!accept(candidate, candidate.band)) continue;
    commit(candidate);
    taken++;
    // 对称件：主立面（给了 doorS）镜像一次，镜像位不合法就保留单件。
    if (candidate.rule.symmetry === 'pair') {
      const twin = mirror(candidate);
      if (twin && accept(twin, twin.band)) commit(twin, true);
    }
  }
}
