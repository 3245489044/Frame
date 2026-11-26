// fixtures 对拍：读取 C# 生成的 tests/fixtures/*.json，逐案比较 TS 内核输出。
// 断言口径：整数/枚举 exact；float32 输入按 Math.fround 归一后比较。
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import * as core from '../dist/index.js';

const here = dirname(fileURLToPath(import.meta.url));
const fixturesDir = resolve(here, '../../../../Projects/Plug/Engine/tests/fixtures');

function load(name) {
  return JSON.parse(readFileSync(resolve(fixturesDir, name), 'utf8'));
}

test('fixture: coord3', () => {
  const suite = load('coord3.json');
  for (const testCase of suite.cases) {
    const { x, y, z, chunkSize } = testCase.input;
    const cell = { x, y, z };
    const chunk = core.chunkOf(cell, chunkSize);

    assert.deepEqual(chunk, testCase.expected.chunk, `${testCase.id} chunk`);
    assert.deepEqual(core.chunkOrigin(chunk, chunkSize), testCase.expected.chunkOrigin, `${testCase.id} origin`);
    assert.equal(core.localIndex(cell, chunkSize), testCase.expected.localIndex, `${testCase.id} localIndex`);
    assert.deepEqual(
      core.localAxes(testCase.expected.localIndex, chunkSize),
      { x: x & (chunkSize - 1), y: y & (chunkSize - 1), z: z & (chunkSize - 1) },
      `${testCase.id} localAxes`,
    );
    assert.equal(core.chunkKeyString(chunk), testCase.expected.mathChunk.key, `${testCase.id} key`);
    assert.deepEqual(core.chunkOfKey(core.chunkKey(chunk)), chunk, `${testCase.id} key roundtrip`);
  }
});

test('fixture: edit-commit', () => {
  const suite = load('edit-commit.json');
  const { chunkSize, formula, writes } = suite.input;

  const store = new core.EditStore(chunkSize);
  const dirty = new core.DirtyTracker();
  const session = new core.WriteSession(store, dirty, formula);

  for (const write of writes) {
    const result = session.trySet(write.x, write.y, write.z, write.value);
    assert.equal(result.accepted, write.accepted, `write(${write.x},${write.y},${write.z}) accepted`);
    assert.equal(result.rejection, write.rejection, `write(${write.x},${write.y},${write.z}) rejection`);
  }

  const committed = session.commit();
  assert.deepEqual(committed.stamp, suite.expected.stamp, 'stamp');
  assert.equal(session.feedHead, suite.expected.feedHead, 'feedHead');
  assert.equal(committed.batch.sequence, suite.expected.batch.sequence, 'batch.sequence');
  assert.equal(committed.batch.kind, suite.expected.batch.kind, 'batch.kind');
  assert.deepEqual(committed.batch.chunks, suite.expected.batch.chunks, 'batch.chunks');

  for (const readback of suite.expected.readback) {
    const value = store.readCell({ x: readback.x, y: readback.y, z: readback.z });
    assert.deepEqual(value, readback.value, `readback(${readback.x},${readback.y},${readback.z})`);
  }
});

test('fixture: dirty-drain', () => {
  const suite = load('dirty-drain.json');
  const { chunkSize } = suite.input;
  const tracker = new core.DirtyTracker();

  for (const round of suite.expected.rounds) {
    if (round.round === 1) {
      assert.equal(tracker.beginChange(), round.version, 'round1 version');
      tracker.markRegion({ x: 0, y: 0, z: 0 }, { x: 31, y: 31, z: 31 }, chunkSize);
    } else if (round.round === 2) {
      assert.equal(tracker.beginChange(), round.version, 'round2 version');
      tracker.markCube({ x: 31, y: 1, z: 1 }, 1, chunkSize);
    }

    assert.equal(tracker.currentVersion, round.version, `round${round.round} currentVersion`);
    const drained = tracker.drain().map((chunk) => ({
      x: chunk.coord.x,
      y: chunk.coord.y,
      z: chunk.coord.z,
      version: chunk.version,
    }));
    assert.equal(drained.length, round.pending, `round${round.round} pending`);
    assert.deepEqual(drained, round.chunks, `round${round.round} chunks`);
  }
});

test('fixture: voxel-blend', () => {
  const suite = load('voxel-blend.json');
  for (const testCase of suite.cases) {
    const result = core.blendTo(testCase.input.from, testCase.input.to, testCase.input.t);
    assert.deepEqual(result, testCase.expected, testCase.id);
  }
});

test('fixture: macro-rgba', () => {
  const suite = load('macro-rgba.json');
  for (const testCase of suite.cases) {
    const state = core.macroState(
      testCase.input.density,
      testCase.input.r,
      testCase.input.g,
      testCase.input.b,
    );

    assert.equal(core.isMacroEmpty(state), testCase.expected.isEmpty, `${testCase.id} isEmpty`);
    assert.equal(core.macroSymbol(state), testCase.expected.symbol, `${testCase.id} symbol`);

    const rgba = new Uint8Array(4);
    core.writeRgba(state, rgba);
    assert.deepEqual([...rgba], testCase.expected.rgba, `${testCase.id} rgba`);
  }
});
