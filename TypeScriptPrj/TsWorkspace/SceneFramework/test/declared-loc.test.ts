import { describe, expect, it } from "vitest";
import {
  DeclaredLocProvider,
  DiagnosticCode,
  type SceneDecl,
  mat4TransformPoint,
  vec3,
} from "../src/index.js";

function baseDecl(overrides: Partial<SceneDecl> = {}): SceneDecl {
  return {
    id: "declared-test",
    version: 1,
    matrix: { dockOrigin: { pos: [10, 0, 0] } },
    locs: {
      "dock.gate": { at: "dockOrigin", tags: ["outdoor"] },
      "dock.stack": {
        placements: ["row0", "row1"],
        params: { layer: "A" },
        tags: ["yard"],
      },
      "bad.matrix": { at: "nope" },
      "empty.loc": {},
      ambiguous: { at: "dockOrigin", placements: ["row0"] },
    },
    placements: [
      { id: "row0", transform: { pos: [0, 0, 0] }, params: { slot: 0 } },
      {
        id: "row1",
        parent: "row0",
        transform: { pos: [0, 0, 6] },
        params: { slot: 1, layer: "B" },
        tags: ["row"],
      },
    ],
    nodes: [],
    anchors: [],
    ...overrides,
  };
}

describe("DeclaredLocProvider 直接坐标", () => {
  it("matrix 引用生成单个落点", () => {
    const provider = new DeclaredLocProvider(baseDecl());
    const result = provider.resolve("dock.gate");
    expect(result.ok).toBe(true);
    expect(result.placements).toHaveLength(1);
    const position = mat4TransformPoint(result.placements[0].matrix, vec3());
    expect(position).toEqual({ x: 10, y: 0, z: 0 });
    expect(result.placements[0].id).toBe("dock.gate");
    expect(result.placements[0].tags).toEqual(["outdoor"]);
  });
});

describe("DeclaredLocProvider 多落点", () => {
  it("父级变换合成，参数按 placement 覆盖 loc", () => {
    const provider = new DeclaredLocProvider(baseDecl());
    const result = provider.resolve("dock.stack");
    expect(result.ok).toBe(true);
    expect(result.placements).toHaveLength(2);

    const [row0, row1] = result.placements;
    expect(mat4TransformPoint(row0.matrix, vec3())).toEqual({ x: 0, y: 0, z: 0 });
    expect(mat4TransformPoint(row1.matrix, vec3())).toEqual({ x: 0, y: 0, z: 6 });

    expect(row0.params).toEqual({ layer: "A", slot: 0 });
    expect(row1.params).toEqual({ layer: "B", slot: 1 });
    expect(row1.tags).toEqual(["yard", "row"]);
  });
});

describe("DeclaredLocProvider 未命中", () => {
  it("未知 loc 返回 ok=false 并诊断", () => {
    const result = new DeclaredLocProvider(baseDecl()).resolve("ghost");
    expect(result.ok).toBe(false);
    expect(result.placements).toEqual([]);
    expect(result.diagnostics.map((item) => item.code)).toContain(DiagnosticCode.LocUnresolved);
  });

  it("未知 matrix 不产出落点", () => {
    const result = new DeclaredLocProvider(baseDecl()).resolve("bad.matrix");
    expect(result.ok).toBe(false);
    expect(result.diagnostics.map((item) => item.code)).toContain(DiagnosticCode.LocUnknownMatrix);
  });

  it("空 loc 报错", () => {
    const result = new DeclaredLocProvider(baseDecl()).resolve("empty.loc");
    expect(result.ok).toBe(false);
    expect(result.diagnostics.map((item) => item.code)).toContain(DiagnosticCode.LocNoPlacements);
  });

  it("同时声明 at 与 placements 视为歧义", () => {
    const result = new DeclaredLocProvider(baseDecl()).resolve("ambiguous");
    expect(result.ok).toBe(false);
    expect(result.diagnostics.map((item) => item.code)).toContain(DiagnosticCode.LocAmbiguous);
  });
});

describe("DeclaredLocProvider 声明缺陷", () => {
  it("父级成环时报告错误且不产出", () => {
    const decl = baseDecl({
      locs: { loop: { placements: ["a"] } },
      placements: [
        { id: "a", parent: "b", transform: { pos: [0, 0, 0] } },
        { id: "b", parent: "a", transform: { pos: [0, 0, 0] } },
      ],
    });
    const result = new DeclaredLocProvider(decl).resolve("loop");
    expect(result.ok).toBe(false);
    expect(result.diagnostics.map((item) => item.code)).toContain(
      DiagnosticCode.PlacementParentCycle,
    );
  });

  it("重复 placement id 在任一解析中都能看到诊断", () => {
    const decl = baseDecl({
      placements: [
        { id: "dup", transform: { pos: [0, 0, 0] } },
        { id: "dup", transform: { pos: [1, 0, 0] } },
      ],
      locs: { gate: { at: "dockOrigin" } },
    });
    const result = new DeclaredLocProvider(decl).resolve("gate");
    expect(result.diagnostics.map((item) => item.code)).toContain(
      DiagnosticCode.DuplicatePlacementId,
    );
  });
});
