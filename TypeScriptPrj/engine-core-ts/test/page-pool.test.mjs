// 页池与 page table（方案 §2.3 T4）：LRU 淘汰未 pin 页、非法容量显式抛错、stats 与行为一致。
import test from 'node:test';
import assert from 'node:assert/strict';

import { PagePool, PageTable } from '../dist/page-pool.js';

test('构造：capacity <= 0 或非整数显式抛错', () => {
  assert.throws(() => new PagePool(0), RangeError);
  assert.throws(() => new PagePool(-1), RangeError);
  assert.throws(() => new PagePool(1.5), RangeError);
  assert.throws(() => new PagePool(Number.NaN), RangeError);
  assert.throws(() => new PagePool(Number.POSITIVE_INFINITY), RangeError);
});

test('acquire：首次分配槽位并计入 miss，get 只查不改账', () => {
  const pool = new PagePool(3);
  assert.deepEqual(pool.stats, { used: 0, capacity: 3, evictions: 0, hits: 0, misses: 0 });

  const slotA = pool.acquire('a');
  const slotB = pool.acquire('b');
  assert.ok(Number.isInteger(slotA) && Number.isInteger(slotB));
  assert.notEqual(slotA, slotB);
  assert.equal(pool.get('a'), slotA);
  assert.equal(pool.get('b'), slotB);
  assert.equal(pool.get('missing'), undefined);
  assert.deepEqual(pool.stats, { used: 2, capacity: 3, evictions: 0, hits: 0, misses: 2 });
});

test('acquire：命中返回原槽位、计入 hit、不新增页', () => {
  const pool = new PagePool(2);
  const slotA = pool.acquire('a');
  assert.equal(pool.acquire('a'), slotA);
  assert.deepEqual(pool.stats, { used: 1, capacity: 2, evictions: 0, hits: 1, misses: 1 });
});

test('LRU：满时淘汰最久未 acquire 的未 pin 页并复用槽位', () => {
  const pool = new PagePool(2);
  const slotA = pool.acquire('a');
  const slotB = pool.acquire('b');
  assert.equal(pool.acquire('a'), slotA); // a 变为最近使用
  assert.equal(pool.acquire('c'), slotB); // 淘汰更久的 b，复用其槽位

  assert.equal(pool.get('b'), undefined);
  assert.equal(pool.get('a'), slotA);
  assert.equal(pool.get('c'), slotB);
  assert.deepEqual(pool.stats, { used: 2, capacity: 2, evictions: 1, hits: 1, misses: 3 });
});

test('pin：被 pin 的页跳过淘汰；全部 pin 且满时显式抛错', () => {
  const pool = new PagePool(2);
  const slotA = pool.acquire('a');
  pool.pin('a');
  const slotB = pool.acquire('b');
  pool.pin('b');

  assert.throws(() => pool.acquire('c'), /pinned/);
  assert.equal(pool.get('a'), slotA);
  assert.equal(pool.get('b'), slotB);
  assert.deepEqual(pool.stats, { used: 2, capacity: 2, evictions: 0, hits: 0, misses: 2 });
});

test('unpin：解除 pin 后重新可被淘汰', () => {
  const pool = new PagePool(2);
  const slotA = pool.acquire('a');
  pool.pin('a');
  const slotB = pool.acquire('b');
  pool.unpin('a');

  assert.equal(pool.acquire('c'), slotA); // a 最久未使用，解除 pin 后成为淘汰目标
  assert.equal(pool.get('a'), undefined);
  assert.equal(pool.get('b'), slotB);
  assert.equal(pool.stats.evictions, 1);
  assert.equal(pool.stats.used, 2);
});

test('release：释放槽位、不计淘汰、槽位可复用', () => {
  const pool = new PagePool(2);
  const slotA = pool.acquire('a');
  pool.acquire('b');
  pool.release('a');

  assert.equal(pool.get('a'), undefined);
  assert.equal(pool.stats.used, 1);
  assert.equal(pool.stats.evictions, 0);
  assert.equal(pool.acquire('c'), slotA);
  assert.equal(pool.stats.used, 2);
});

test('越界操作显式抛错：未知 key 的 pin/unpin/release、未 pin 页的 unpin', () => {
  const pool = new PagePool(1);
  assert.throws(() => pool.pin('x'), /not resident/);
  assert.throws(() => pool.unpin('x'), /not resident/);
  assert.throws(() => pool.release('x'), /not resident/);

  pool.acquire('a');
  assert.throws(() => pool.unpin('a'), /not pinned/);
  assert.equal(pool.stats.used, 1);
});

test('容量 1：单页驻留，换页即淘汰且槽位恒为 0', () => {
  const pool = new PagePool(1);
  assert.equal(pool.acquire('a'), 0);
  assert.equal(pool.acquire('b'), 0);
  assert.equal(pool.get('a'), undefined);
  assert.equal(pool.get('b'), 0);
  assert.deepEqual(pool.stats, { used: 1, capacity: 1, evictions: 1, hits: 0, misses: 2 });
});

test('反复换页：槽位落在 [0, capacity)，used 不越界，hits+misses = acquire 次数', () => {
  const capacity = 3;
  const pool = new PagePool(capacity);
  const acquires = 50;
  for (let i = 0; i < acquires; i++) {
    const slot = pool.acquire(i % 7);
    assert.ok(Number.isInteger(slot) && slot >= 0 && slot < capacity, `slot=${slot}`);
    assert.ok(pool.stats.used <= capacity);
  }

  const stats = pool.stats;
  assert.equal(stats.used, capacity);
  assert.equal(stats.hits, 0); // 轮转周期 7 > 容量 3，无页在被换出前再次命中
  assert.equal(stats.misses, acquires);
  assert.equal(stats.hits + stats.misses, acquires);
  assert.equal(stats.evictions, acquires - capacity);
});

test('PageTable：空表导出 0 长度', () => {
  const data = new PageTable().toTextureData();
  assert.ok(data instanceof Uint32Array);
  assert.equal(data.length, 0);
});

test('PageTable：每项 4×u32 = keyLow,keyHigh,slot,0', () => {
  const table = new PageTable();
  table.set(0x1_0000_0002n, 3);
  table.set(7n, 0);

  assert.deepEqual([...table.toTextureData()], [2, 1, 3, 0, 7, 0, 0, 0]);
});

test('PageTable：同 key 覆盖 slot 保持首次写入位次', () => {
  const table = new PageTable();
  table.set(1n, 0);
  table.set(2n, 1);
  table.set(1n, 5);

  assert.deepEqual([...table.toTextureData()], [1, 0, 5, 0, 2, 0, 1, 0]);
});

test('PageTable：delete 移除键并返回是否存在，其余位次不变', () => {
  const table = new PageTable();
  table.set(1n, 0);
  table.set(2n, 1);

  assert.equal(table.delete(1n), true);
  assert.equal(table.delete(1n), false);
  assert.deepEqual([...table.toTextureData()], [2, 0, 1, 0]);
});

test('PageTable：非法 slot 显式抛错且不落地', () => {
  const table = new PageTable();
  assert.throws(() => table.set(1n, -1), RangeError);
  assert.throws(() => table.set(1n, 1.5), RangeError);
  assert.throws(() => table.set(1n, 0x1_0000_0000), RangeError);
  assert.equal(table.toTextureData().length, 0);
});
