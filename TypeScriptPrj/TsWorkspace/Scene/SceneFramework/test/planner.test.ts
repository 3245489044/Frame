import { describe, expect, it } from "vitest";
import {
  DiagnosticCode,
  type LocProvider,
  type SceneDecl,
  mat4Translation,
  planScene,
  vec3,
} from "../src/index.js";

function dockDecl(): SceneDecl {
  return {
    id: "dock-scene",
    version: 2,
    matrix: { yardOrigin: { pos: [5, 0, 0] } },
    locs: {
      yard: { at: "yardOrigin" },
      row: {
        placements: ["slot0", "slot1"],
        params: { zone: "row", slot: "loc" },
        tags: ["indoor"],
      },
    },
    placements: [
      { id: "slot0", transform: { pos: [0, 0, 0] }, params: { slot: 0 } },
      { id: "slot1", parent: "slot0", transform: { pos: [0, 0, 8] }, params: { slot: 1 } },
    ],
    nodes: [
      { id: "lamp", loc: "yard", kind: "lamp", params: { tint: "warm" }, tags: ["prop"] },
      {
        id: "crate",
        loc: "row",
        kind: "crate",
        params: { slot: "node", tint: "wood" },
        tags: ["prop"],
        collider: { size: [2, 2, 2], offset: [0, 1, 0] },
      },
      { id: "ghost", loc: "missing", kind: "crate" },
    ],
    anchors: [{ id: "spawn", loc: "yard", kind: "spawn", params: { yaw: 1 } }],
  };
}

describe("ScenePlanner 连接节点与落点", () => {
  it("同一节点按多个落点展开，key 唯一", () => {
    const plan = planScene(dockDecl());
    expect(plan.sceneId).toBe("dock-scene");
    expect(plan.version).toBe(2);
    expect(plan.objects.map((object) => object.key)).toEqual([
      "lamp::yard",
      "crate::slot0",
      "crate::slot1",
    ]);
  });

  it("落点参数覆盖节点参数，tags 合并去重", () => {
    const plan = planScene(dockDecl());
    const crate0 = plan.objects.find((object) => object.key === "crate::slot0")!;
    const crate1 = plan.objects.find((object) => object.key === "crate::slot1")!;

    expect(crate0.params).toEqual({ slot: 0, tint: "wood", zone: "row" });
    expect(crate1.params).toEqual({ slot: 1, tint: "wood", zone: "row" });
    expect(crate0.tags).toEqual(["prop", "indoor"]);
    expect(crate0.position).toEqual({ x: 0, y: 0, z: 0 });
    expect(crate1.position).toEqual({ x: 0, y: 0, z: 8 });
  });

  it("碰撞体使用落点世界矩阵", () => {
    const plan = planScene(dockDecl());
    expect(plan.colliders).toHaveLength(2);
    const first = plan.colliders[0];
    expect(first.nodeId).toBe("crate");
    expect(first.placementId).toBe("slot0");
    expect(first.min).toEqual({ x: -1, y: 0, z: -1 });
    expect(first.max).toEqual({ x: 1, y: 2, z: 1 });
  });

  it("锚点与节点共用同一 loc 反解结果", () => {
    const plan = planScene(dockDecl());
    expect(plan.anchors).toHaveLength(1);
    expect(plan.anchors[0]).toMatchObject({
      key: "spawn::yard",
      id: "spawn",
      kind: "spawn",
      loc: "yard",
      params: { yaw: 1 },
      position: { x: 5, y: 0, z: 0 },
    });
  });

  it("未命中 loc 只产生诊断，不产出对象", () => {
    const plan = planScene(dockDecl());
    expect(plan.objects.some((object) => object.id === "ghost")).toBe(false);
    expect(plan.diagnostics.map((item) => item.code)).toContain(DiagnosticCode.LocUnresolved);
  });

  it("同一 decl 重复 plan 结果确定", () => {
    expect(JSON.stringify(planScene(dockDecl()))).toBe(JSON.stringify(planScene(dockDecl())));
  });
});

describe("ScenePlanner 自定义 LocProvider", () => {
  it("完全接管 loc 反解，不依赖 decl.locs", () => {
    const provider: LocProvider = {
      resolve(loc) {
        if (loc !== "virtual") {
          return { ok: false, loc, placements: [], diagnostics: [] };
        }
        return {
          ok: true,
          loc,
          placements: [
            {
              id: "v0",
              loc,
              matrix: mat4Translation(vec3(1, 2, 3)),
              params: { from: "provider" },
              tags: [],
            },
          ],
          diagnostics: [],
        };
      },
    };

    const plan = planScene(
      {
        id: "provider-scene",
        version: 1,
        locs: {},
        nodes: [{ id: "node", loc: "virtual", kind: "marker", params: { from: "node" } }],
        anchors: [],
      },
      { locProvider: provider },
    );

    expect(plan.objects).toHaveLength(1);
    expect(plan.objects[0].position).toEqual({ x: 1, y: 2, z: 3 });
    expect(plan.objects[0].params).toEqual({ from: "provider" });
  });

  it("provider 未给诊断时由 planner 补 plan/unknown-loc", () => {
    const provider: LocProvider = {
      resolve(loc) {
        return { ok: false, loc, placements: [], diagnostics: [] };
      },
    };

    const plan = planScene(
      {
        id: "provider-scene",
        version: 1,
        locs: {},
        nodes: [{ id: "node", loc: "nowhere", kind: "marker" }],
        anchors: [],
      },
      { locProvider: provider },
    );

    expect(plan.objects).toEqual([]);
    expect(plan.diagnostics.map((item) => item.code)).toContain(DiagnosticCode.PlanUnknownLoc);
  });
});
