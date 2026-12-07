import { describe, expect, it } from "vitest";
import { AabbPhysicsWorld, vec3 } from "../src/index.js";

describe("AabbPhysicsWorld 盒管理", () => {
  it("添加、居中添加、按身份移除", () => {
    const world = new AabbPhysicsWorld();
    const first = world.addBox(vec3(-1, 0, -1), vec3(1, 2, 1));
    const second = world.addBoxCenter(vec3(5, 1, 5), vec3(2, 2, 2));
    expect(world.boxes).toHaveLength(2);
    expect(second.min).toEqual({ x: 4, y: 0, z: 4 });
    expect(second.max).toEqual({ x: 6, y: 2, z: 6 });

    world.removeBoxes([first]);
    expect(world.boxes).toEqual([second]);
    world.removeBoxes([first]);
    expect(world.boxes).toHaveLength(1);

    world.clear();
    expect(world.boxes).toHaveLength(0);
  });
});

describe("AabbPhysicsWorld.move", () => {
  it("下落时落在盒顶并清零竖向速度", () => {
    const world = new AabbPhysicsWorld();
    world.addBox(vec3(-5, 0, -5), vec3(5, 1, 5));
    const pos = vec3(0, 2, 0);
    const vel = vec3(0, -3, 0);
    const result = world.move(pos, vec3(0, -1.5, 0), vel, 0.4, 1.8);

    expect(pos.y).toBe(1);
    expect(vel.y).toBe(0);
    expect(result).toEqual({ onGround: true, hitWall: false, ceiling: false });
  });

  it("水平撞墙时贴到盒面并清零水平速度", () => {
    const world = new AabbPhysicsWorld();
    world.addBox(vec3(2, 0, -1), vec3(3, 2, 1));
    const pos = vec3(0, 0, 0);
    const vel = vec3(2, 0, 0);
    const result = world.move(pos, vec3(3, 0, 0), vel, 0.5, 1.8);

    expect(pos.x).toBe(1.5);
    expect(vel.x).toBe(0);
    expect(result.hitWall).toBe(true);
    expect(result.onGround).toBe(false);
  });

  it("向上顶到盒底时报告 ceiling", () => {
    const world = new AabbPhysicsWorld();
    world.addBox(vec3(-1, 2, -1), vec3(1, 3, 1));
    const pos = vec3(0, 0, 0);
    const vel = vec3(0, 1, 0);
    const result = world.move(pos, vec3(0, 1, 0), vel, 0.4, 1.8);

    expect(pos.y).toBeCloseTo(0.2, 6);
    expect(vel.y).toBe(0);
    expect(result.ceiling).toBe(true);
  });
});

describe("AabbPhysicsWorld 查询", () => {
  it("raycast 命中最近盒面并给出法线", () => {
    const world = new AabbPhysicsWorld();
    world.addBox(vec3(5, -1, -1), vec3(6, 1, 1));
    const hit = world.raycast(vec3(0, 0, 0), vec3(1, 0, 0), 10);
    expect(hit).not.toBeNull();
    expect(hit!.distance).toBeCloseTo(5, 9);
    expect(hit!.point).toEqual({ x: 5, y: 0, z: 0 });
    expect(hit!.normal).toEqual({ x: -1, y: 0, z: 0 });
  });

  it("lineOfSight 被遮挡时失败，射程不足时成功", () => {
    const world = new AabbPhysicsWorld();
    world.addBox(vec3(5, -1, -1), vec3(6, 1, 1));
    expect(world.lineOfSight(vec3(0, 0, 0), vec3(10, 0, 0))).toBe(false);
    expect(world.lineOfSight(vec3(0, 0, 0), vec3(4, 0, 0))).toBe(true);
  });

  it("groundBelow 取脚下最高盒顶", () => {
    const world = new AabbPhysicsWorld();
    world.addBox(vec3(-2, 0, -2), vec3(2, 1, 2));
    world.addBox(vec3(-1, 0, -1), vec3(1, 2, 1));
    expect(world.groundBelow(0, 0, 3)).toBe(2);
    expect(world.groundBelow(1.5, 1.5, 3)).toBe(1);
    expect(world.groundBelow(10, 10, 3)).toBe(0);
  });
});
