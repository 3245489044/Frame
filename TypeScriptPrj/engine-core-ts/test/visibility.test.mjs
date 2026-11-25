// T1 可见性剔除：视锥 6 平面 + 半径球 + 垂直区间；空结果返回空数组，参数非法显式抛。
import test from 'node:test';
import assert from 'node:assert/strict';

import { visibleChunks } from '../dist/visibility.js';

const CS = 1000;

function pose(overrides = {}) {
  return {
    x: 500,
    y: 500,
    z: 500,
    yaw: 0,
    pitch: 0,
    fovY: Math.PI / 2,
    aspect: 1,
    ...overrides,
  };
}

function has(list, x, y, z) {
  return list.some((chunk) => chunk.x === x && chunk.y === y && chunk.z === z);
}

function centerDistance(chunk, camera, cs = CS) {
  const dx = (chunk.x + 0.5) * cs - camera.x;
  const dy = (chunk.y + 0.5) * cs - camera.y;
  const dz = (chunk.z + 0.5) * cs - camera.z;
  return Math.hypot(dx, dy, dz);
}

test('visibility: yaw=0 朝 +X，-X 侧被剔除', () => {
  const camera = pose();
  const visible = visibleChunks(camera, 2500, CS, { minY: 0, maxY: 1000 });

  assert.ok(visible.length > 0, '应有可见区块');
  assert.ok(visible.some((chunk) => chunk.x > 0), '+X 方向区块可见');
  assert.ok(visible.every((chunk) => chunk.x >= 0), '-X 方向区块必须被剔除');
  assert.ok(has(visible, 0, 0, 0), '相机所在区块可见');
  assert.ok(has(visible, 1, 0, 0), '正前方区块可见');
  assert.ok(!has(visible, -1, 0, 0), '正后方区块不可见');
});

test('visibility: yaw=π 朝 -X，+X 侧被剔除', () => {
  const camera = pose({ yaw: Math.PI });
  const visible = visibleChunks(camera, 2500, CS, { minY: 0, maxY: 1000 });

  assert.ok(visible.some((chunk) => chunk.x < 0), '-X 方向区块可见');
  assert.ok(visible.every((chunk) => chunk.x <= 0), '+X 方向区块必须被剔除');
  assert.ok(has(visible, 0, 0, 0), '相机所在区块可见');
  assert.ok(has(visible, -1, 0, 0), '正前方区块可见');
});

test('visibility: 半径球以区块中心计距（边界含、超界剔）', () => {
  const camera = pose({ fovY: 3 });
  const visible = visibleChunks(camera, 1000, CS, { minY: 0, maxY: 1000 });

  assert.ok(has(visible, 0, 0, 0), '中心距 0 的区块可见');
  assert.ok(has(visible, 1, 0, 0), '中心距恰为 1000 的区块可见');
  assert.ok(!has(visible, 2, 0, 0), '中心距 1500 的区块必须被剔除');
  assert.ok(!has(visible, 0, 0, 2), '侧向超距区块必须被剔除');

  for (const chunk of visible) {
    const distance = centerDistance(chunk, camera);
    assert.ok(distance <= 1000 + 1e-6, `区块 ${chunk.x},${chunk.y},${chunk.z} 距离 ${distance} 超界`);
  }
});

test('visibility: 垂直区间裁剪，区间外返回空数组', () => {
  const camera = pose();
  const onlyGround = visibleChunks(camera, 3000, CS, { minY: 1, maxY: 999 });

  assert.ok(onlyGround.length > 0);
  assert.ok(onlyGround.every((chunk) => chunk.y === 0), '垂直区间只覆盖 cy=0');

  const empty = visibleChunks(camera, 3000, CS, { minY: 5000, maxY: 6000 });
  assert.deepEqual(empty, [], '无可见区块时返回空数组而非抛错');
});

test('visibility: 结果按区块中心距离升序且确定性可复算', () => {
  const camera = pose({ fovY: 3 });
  const visible = visibleChunks(camera, 4000, CS, { minY: 1, maxY: 999 });

  assert.ok(visible.length > 1);
  for (let i = 1; i < visible.length; i++) {
    const previous = centerDistance(visible[i - 1], camera);
    const current = centerDistance(visible[i], camera);
    assert.ok(current >= previous - 1e-9, `第 ${i} 项距离 ${current} 小于前一项 ${previous}`);
  }

  assert.deepEqual(
    visibleChunks(camera, 4000, CS, { minY: 1, maxY: 999 }),
    visible,
    '同输入同输出',
  );
});

test('visibility: 俯视时下方区块可见、上方区块被视锥剔除', () => {
  const camera = pose({ x: 500, y: 4000, z: 500, pitch: -Math.PI / 2 });
  const visible = visibleChunks(camera, 5000, CS, { minY: -2000, maxY: 6000 });

  assert.ok(has(visible, 0, -1, 0), '正下方区块可见');
  assert.ok(!has(visible, 0, 5, 0), '完全在身后上方的区块必须被剔除');
});

test('visibility: 非法参数显式抛错', () => {
  const cases = [
    () => visibleChunks(pose({ fovY: 0 }), 1000, CS, { minY: 0, maxY: 1 }),
    () => visibleChunks(pose({ fovY: Math.PI }), 1000, CS, { minY: 0, maxY: 1 }),
    () => visibleChunks(pose({ aspect: 0 }), 1000, CS, { minY: 0, maxY: 1 }),
    () => visibleChunks(pose(), -1, CS, { minY: 0, maxY: 1 }),
    () => visibleChunks(pose(), 1000, 0, { minY: 0, maxY: 1 }),
    () => visibleChunks(pose(), 1000, CS, { minY: 2, maxY: 1 }),
    () => visibleChunks(pose({ x: Number.NaN }), 1000, CS, { minY: 0, maxY: 1 }),
  ];

  for (const run of cases) {
    assert.throws(run, /visibleChunks:/, '参数非法必须显式抛错');
  }
});
