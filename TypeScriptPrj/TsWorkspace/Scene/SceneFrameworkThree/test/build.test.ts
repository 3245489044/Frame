import { describe, expect, it } from "vitest";
import * as THREE from "three";
import { AabbPhysicsWorld, type SceneDecl, planScene } from "scene-framework";
import {
  AabbPhysicsSink,
  ArrayColliderSink,
  BatchCollector,
  MaterialLibrary,
  PropRegistry,
  buildScene,
} from "../src/index.js";

function adapterDecl(): SceneDecl {
  return {
    id: "adapter-scene",
    version: 1,
    matrix: {},
    locs: {
      row: { placements: ["p0", "p1"] },
    },
    placements: [
      { id: "p0", transform: { pos: [0, 0, 0] } },
      { id: "p1", transform: { pos: [0, 0, 8] } },
    ],
    nodes: [
      {
        id: "crate",
        loc: "row",
        kind: "crate",
        collider: { size: [2, 2, 2], offset: [0, 1, 0] },
      },
      { id: "mystery", loc: "row", kind: "unregistered" },
    ],
  };
}

describe("buildScene", () => {
  it("把 plan 构建成 InstancedMesh，并写入自定义实例属性", () => {
    const geometry = new THREE.BoxGeometry(1, 1, 1);
    const material = new THREE.MeshStandardMaterial();
    const updates: number[] = [];
    let disposed = false;

    const registry = new PropRegistry().register({
      kind: "crate",
      build(ctx, _params, object) {
        ctx.batches.ensure("crate", {
          geometry,
          material,
          instanceAttributes: [
            { name: "aSlBox", itemSize: 4 },
            { name: "aSlId", itemSize: 1 },
          ],
        });
        ctx.batches.add("crate", object.matrix, {
          aSlBox: [1, 1, 1, 0],
          aSlId: [object.placementId === "p0" ? 1 : 2],
        });
        ctx.addUpdate((dt) => updates.push(dt));
        ctx.addDisposer(() => {
          disposed = true;
        });
      },
    });

    const materials = new MaterialLibrary();
    materials.register("crate", material, { programCacheKey: "adapter-crate" });
    const colliders = new ArrayColliderSink();

    const instance = buildScene(planScene(adapterDecl()), {
      registry,
      materials,
      colliders,
      seed: 5,
    });

    expect(instance.root.name).toBe("adapter-scene");

    const mesh = instance.root.children.find(
      (child) => (child as THREE.InstancedMesh).isInstancedMesh,
    ) as THREE.InstancedMesh;
    expect(mesh).toBeDefined();
    expect(mesh.count).toBe(2);

    const matrix = new THREE.Matrix4();
    mesh.getMatrixAt(1, matrix);
    const position = new THREE.Vector3().setFromMatrixPosition(matrix);
    expect(position.toArray()).toEqual([0, 0, 8]);

    const aSlBox = mesh.geometry.getAttribute("aSlBox") as THREE.InstancedBufferAttribute;
    expect(aSlBox.itemSize).toBe(4);
    expect(Array.from(aSlBox.array)).toEqual([1, 1, 1, 0, 1, 1, 1, 0]);

    const aSlId = mesh.geometry.getAttribute("aSlId") as THREE.InstancedBufferAttribute;
    expect(Array.from(aSlId.array)).toEqual([1, 2]);

    expect(colliders.colliders).toHaveLength(2);
    expect(colliders.colliders[1].min).toEqual({ x: -1, y: 0, z: 7 });

    expect(instance.diagnostics.map((item) => item.code)).toContain("build/unknown-kind");
    expect(material.customProgramCacheKey()).toBe("adapter-crate");
    expect(materials.owns(material)).toBe(true);

    instance.update(0.016);
    expect(updates).toEqual([0.016]);

    instance.dispose();
    expect(disposed).toBe(true);
    expect(instance.root.children).toHaveLength(0);
    instance.dispose();
  });
});

describe("BatchCollector 约束", () => {
  it("未 ensure 或缺少实例属性时抛出错误", () => {
    const collector = new BatchCollector();
    const geometry = new THREE.BoxGeometry();
    const material = new THREE.MeshBasicMaterial();

    expect(() => collector.add("missing", [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1])).toThrow();

    collector.ensure("batch", {
      geometry,
      material,
      instanceAttributes: [{ name: "aSlId", itemSize: 1 }],
    });
    expect(() => collector.add("batch", [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1])).toThrow();

    collector.add("batch", [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1], { aSlId: [3] });
    expect(collector.count("batch")).toBe(1);

    expect(() => collector.ensure("batch", { geometry, material: new THREE.MeshBasicMaterial() })).toThrow();
  });
});

describe("MaterialLibrary 约束", () => {
  it("重复 key 抛出，dispose 释放自有材质", () => {
    const library = new MaterialLibrary();
    const material = new THREE.MeshBasicMaterial();
    library.register("wall", material);
    expect(() => library.register("wall", new THREE.MeshBasicMaterial())).toThrow();
    expect(library.require("wall")).toBe(material);
    expect(library.keys()).toEqual(["wall"]);
    library.dispose();
    expect(library.keys()).toEqual([]);
  });
});

describe("AabbPhysicsSink", () => {
  it("把碰撞盒写入 AabbPhysicsWorld", () => {
    const world = new AabbPhysicsWorld();
    const sink = new AabbPhysicsSink(world);
    sink.add({ min: { x: -1, y: 0, z: -1 }, max: { x: 1, y: 2, z: 1 } });
    expect(world.boxes).toHaveLength(1);
    expect(world.boxes[0].max).toEqual({ x: 1, y: 2, z: 1 });
  });
});
