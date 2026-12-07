import { describe, expect, it } from "vitest";
import {
  aabbFromBox,
  mat4Compose,
  mat4Multiply,
  mat4TransformPoint,
  mat4Translation,
  quatFromEuler,
  quatRotate,
  toVec3,
  vec3,
} from "../src/index.js";

const near = (value: number, expected: number) => expect(value).toBeCloseTo(expected, 9);

describe("toVec3", () => {
  it("接受数字、元组与对象写法", () => {
    expect(toVec3(2)).toEqual({ x: 2, y: 2, z: 2 });
    expect(toVec3([1, 2])).toEqual({ x: 1, y: 2, z: 0 });
    expect(toVec3({ y: 5 })).toEqual({ x: 0, y: 5, z: 0 });
    expect(toVec3(undefined, 1)).toEqual({ x: 1, y: 1, z: 1 });
  });
});

describe("quatFromEuler", () => {
  it("绕 Y 轴 90° 把 +X 转到 -Z", () => {
    const q = quatFromEuler({ x: 0, y: Math.PI / 2, z: 0 });
    const v = quatRotate(q, vec3(1, 0, 0));
    near(v.x, 0);
    near(v.y, 0);
    near(v.z, -1);
  });

  it("零旋转是单位四元数", () => {
    expect(quatFromEuler()).toEqual({ x: 0, y: 0, z: 0, w: 1 });
  });
});

describe("mat4Compose / mat4Multiply", () => {
  it("按 缩放 → 旋转 → 平移 组合点", () => {
    const matrix = mat4Compose(
      vec3(1, 2, 3),
      quatFromEuler({ x: 0, y: Math.PI / 2, z: 0 }),
      vec3(2, 2, 2),
    );
    const point = mat4TransformPoint(matrix, vec3(1, 0, 0));
    near(point.x, 1);
    near(point.y, 2);
    near(point.z, 1);
  });

  it("父矩阵后乘局部矩阵，坐标先局部后父级", () => {
    const parent = mat4Translation(vec3(10, 0, 0));
    const local = mat4Translation(vec3(0, 5, 0));
    const point = mat4TransformPoint(mat4Multiply(parent, local), vec3());
    near(point.x, 10);
    near(point.y, 5);
    near(point.z, 0);
  });
});

describe("aabbFromBox", () => {
  it("无旋转时按尺寸与偏移求盒", () => {
    const box = aabbFromBox(mat4Translation(vec3()), vec3(2, 4, 6), vec3(0, 1, 0));
    expect(box.min).toEqual({ x: -1, y: -1, z: -3 });
    expect(box.max).toEqual({ x: 1, y: 3, z: 3 });
  });

  it("旋转 90° 后交换 X/Z 半径", () => {
    const matrix = mat4Compose(
      vec3(),
      quatFromEuler({ x: 0, y: Math.PI / 2, z: 0 }),
      vec3(1, 1, 1),
    );
    const box = aabbFromBox(matrix, vec3(2, 4, 6));
    near(box.min.x, -3);
    near(box.max.x, 3);
    near(box.min.z, -1);
    near(box.max.z, 1);
  });
});
