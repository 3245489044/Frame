import { describe, expect, it } from "vitest";
import { DiagnosticCode, type SceneDecl, validateSceneDecl } from "../src/index.js";

function validDecl(overrides: Partial<SceneDecl> = {}): SceneDecl {
  return {
    id: "valid-scene",
    version: 1,
    matrix: { origin: { pos: [0, 0, 0] } },
    locs: {
      start: { at: "origin" },
      row: { placements: ["slot0"] },
    },
    placements: [{ id: "slot0", transform: { pos: [1, 0, 0] } }],
    nodes: [{ id: "lamp", loc: "start", kind: "lamp" }],
    anchors: [{ id: "spawn", loc: "start" }],
    ...overrides,
  };
}

const codes = (decl: SceneDecl) => validateSceneDecl(decl).map((item) => item.code);

describe("validateSceneDecl", () => {
  it("合法声明没有诊断", () => {
    expect(validateSceneDecl(validDecl())).toEqual([]);
  });

  it("场景 id 与 version", () => {
    const found = codes(validDecl({ id: " ", version: -1 }));
    expect(found).toContain(DiagnosticCode.SceneIdEmpty);
    expect(found).toContain(DiagnosticCode.SceneVersionInvalid);
  });

  it("节点 id 重复、缺少 loc、kind 与非法碰撞尺寸", () => {
    const found = codes(
      validDecl({
        nodes: [
          { id: "dup", loc: "start", kind: "lamp" },
          { id: "dup", loc: "", kind: "" },
          { id: "box", loc: "start", kind: "crate", collider: { size: [0, 1, 1] } },
        ],
      }),
    );
    expect(found).toContain(DiagnosticCode.DuplicateNodeId);
    expect(found).toContain(DiagnosticCode.NodeLocEmpty);
    expect(found).toContain(DiagnosticCode.NodeKindEmpty);
    expect(found).toContain(DiagnosticCode.ColliderSizeInvalid);
  });

  it("锚点 id 重复", () => {
    const found = codes(
      validDecl({
        anchors: [
          { id: "spawn", loc: "start" },
          { id: "spawn", loc: "start" },
        ],
      }),
    );
    expect(found).toContain(DiagnosticCode.DuplicateAnchorId);
  });

  it("placement 父级缺失与成环", () => {
    const missingParent = codes(
      validDecl({
        placements: [{ id: "slot0", parent: "nope", transform: { pos: [0, 0, 0] } }],
      }),
    );
    expect(missingParent).toContain(DiagnosticCode.PlacementParentMissing);

    const cyclic = codes(
      validDecl({
        placements: [
          { id: "slot0", parent: "slot1", transform: { pos: [0, 0, 0] } },
          { id: "slot1", parent: "slot0", transform: { pos: [0, 0, 0] } },
        ],
      }),
    );
    expect(cyclic).toContain(DiagnosticCode.PlacementParentCycle);
  });

  it("loc 空声明、歧义与悬空引用", () => {
    const found = codes(
      validDecl({
        locs: {
          empty: {},
          ambiguous: { at: "origin", placements: ["slot0"] },
          badMatrix: { at: "nope" },
          badPlacement: { placements: ["nope"] },
        },
      }),
    );
    expect(found).toContain(DiagnosticCode.LocEmpty);
    expect(found).toContain(DiagnosticCode.LocAmbiguous);
    expect(found).toContain(DiagnosticCode.LocUnknownMatrix);
    expect(found).toContain(DiagnosticCode.LocUnknownPlacement);
  });

  it("重复 placement id", () => {
    const found = codes(
      validDecl({
        placements: [
          { id: "slot0", transform: { pos: [0, 0, 0] } },
          { id: "slot0", transform: { pos: [1, 0, 0] } },
        ],
      }),
    );
    expect(found).toContain(DiagnosticCode.DuplicatePlacementId);
  });
});
