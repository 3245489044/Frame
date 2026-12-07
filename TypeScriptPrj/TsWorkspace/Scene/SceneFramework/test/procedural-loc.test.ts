import { describe, expect, it } from "vitest";
import {
  CompositeLocProvider,
  type LocProvider,
  ProceduralLocProvider,
  mat4TransformPoint,
  vec3,
} from "../src/index.js";

const positionOf = (matrix: readonly number[]) => mat4TransformPoint(matrix, vec3());

describe("ProceduralLocProvider 线段规则", () => {
  it("centered 生成面板中心，yaw 沿线段，params 可带宽度", () => {
    const provider = new ProceduralLocProvider({
      fence: {
        type: "line",
        from: [0, 0, 0],
        to: [10, 0, 0],
        count: 4,
        centered: true,
        yaw: "along",
        params: (index) => ({ width: 2.5, last: index === 3 }),
      },
    });

    const result = provider.resolve("fence");
    expect(result.ok).toBe(true);
    expect(result.placements).toHaveLength(4);
    const positions = result.placements.map((placement) => positionOf(placement.matrix).x);
    expect(positions).toEqual([1.25, 3.75, 6.25, 8.75]);
    expect(result.placements[3].params).toEqual({ width: 2.5, last: true });
    expect(result.placements[0].id).toBe("fence#0");
  });

  it("按 spacing 计算数量，两端分布", () => {
    const provider = new ProceduralLocProvider({
      row: { type: "line", from: [0, 0, 0], to: [0, 0, 6], spacing: 3, yaw: Math.PI / 2 },
    });
    const result = provider.resolve("row");
    expect(result.placements).toHaveLength(3);
    expect(result.placements.map((placement) => positionOf(placement.matrix).z)).toEqual([0, 3, 6]);
  });
});

describe("ProceduralLocProvider 序列与散布", () => {
  it("series 按步长重复", () => {
    const provider = new ProceduralLocProvider({
      stack: { type: "series", origin: [1, 0, 2], step: [0, 3, 0], count: 3, params: (i) => ({ level: i }) },
    });
    const result = provider.resolve("stack");
    expect(result.placements.map((placement) => positionOf(placement.matrix).y)).toEqual([0, 3, 6]);
    expect(result.placements[2].params).toEqual({ level: 2 });
  });

  it("scatter 同 seed 确定、不同 seed 不同，且落在范围内", () => {
    const provider = new ProceduralLocProvider({
      field: { type: "scatter", count: 8, min: [-10, -5], max: [10, 5], yaw: [0, Math.PI] },
    });
    const first = provider.resolve("field", { seed: 7 });
    const second = provider.resolve("field", { seed: 7 });
    const other = provider.resolve("field", { seed: 8 });
    expect(first.placements.map((p) => positionOf(p.matrix))).toEqual(
      second.placements.map((p) => positionOf(p.matrix)),
    );
    expect(first.placements.map((p) => positionOf(p.matrix))).not.toEqual(
      other.placements.map((p) => positionOf(p.matrix)),
    );
    for (const placement of first.placements) {
      const position = positionOf(placement.matrix);
      expect(position.x).toBeGreaterThanOrEqual(-10);
      expect(position.x).toBeLessThanOrEqual(10);
      expect(position.z).toBeGreaterThanOrEqual(-5);
      expect(position.z).toBeLessThanOrEqual(5);
    }
  });

  it("custom 规则可跳过空落点", () => {
    const provider = new ProceduralLocProvider({
      custom: {
        type: "custom",
        count: 3,
        place: (index) => (index === 1 ? null : { position: vec3(index, 0, 0) }),
      },
    });
    const result = provider.resolve("custom");
    expect(result.placements).toHaveLength(2);
    expect(result.placements.map((p) => positionOf(p.matrix).x)).toEqual([0, 2]);
  });
});

describe("CompositeLocProvider", () => {
  it("第一个成功的 provider 生效，失败诊断不混杂", () => {
    const miss: LocProvider = {
      resolve(loc) {
        return {
          ok: false,
          loc,
          placements: [],
          diagnostics: [{ severity: "error", code: "miss", message: "miss" }],
        };
      },
    };
    const hit: LocProvider = {
      resolve(loc) {
        return {
          ok: true,
          loc,
          placements: [
            {
              id: "hit",
              loc,
              matrix: [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 3, 0, 0, 1],
              params: {},
              tags: [],
            },
          ],
          diagnostics: [],
        };
      },
    };

    const composite = new CompositeLocProvider([miss, hit]);
    const result = composite.resolve("anything");
    expect(result.ok).toBe(true);
    expect(result.diagnostics).toEqual([]);
    expect(result.placements).toHaveLength(1);

    const empty = new CompositeLocProvider([miss]).resolve("anything");
    expect(empty.ok).toBe(false);
    expect(empty.diagnostics.map((item) => item.code)).toEqual(["miss"]);
  });
});
