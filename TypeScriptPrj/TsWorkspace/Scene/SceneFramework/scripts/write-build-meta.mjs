#!/usr/bin/env node
/**
 * 写入构建产物元数据 `build/.build-meta.json`（产物契约门禁的校验依据）。
 *
 * 用法：`npm run build`（tsc 之后自动执行），或单独 `node scripts/write-build-meta.mjs [--tsc=5.9.3]`。
 *
 * 字段：
 * - kit / version：包名与版本；
 * - tsc / target / module：编译器版本与有效编译目标（经 TypeScript API 解析 tsconfig 继承链）；
 * - srcHash：`src/**` 全量内容哈希（sha256，hex），用于判定产物是否与当前源码同源。
 *
 * 任何绕过本脚本的构建（例如被别的工具以 ES5 target 重写 build/）都会使元数据缺失或 srcHash 失配，
 * 由 SaltlineExtract 的 `frame-artifacts` 门禁拦下。
 */

import { createHash } from 'node:crypto';
import { createRequire } from 'node:module';
import { existsSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const root = resolve(here, '..');
const pkg = JSON.parse(readFileSync(join(root, 'package.json'), 'utf8'));
const require = createRequire(import.meta.url);

function loadTypeScript() {
  for (const candidate of ['typescript', join(root, 'node_modules', 'typescript')]) {
    try {
      return require(candidate);
    } catch {
      /* 尝试下一个 */
    }
  }
  return null;
}

function listFiles(dir, out = []) {
  for (const name of readdirSync(dir).sort()) {
    const full = join(dir, name);
    const st = statSync(full);
    if (st.isDirectory()) listFiles(full, out);
    else out.push(full);
  }
  return out;
}

const ts = loadTypeScript();
let target = process.argv.find((arg) => arg.startsWith('--target='))?.slice('--target='.length) ?? null;
let moduleKind = process.argv.find((arg) => arg.startsWith('--module='))?.slice('--module='.length) ?? null;
if (ts) {
  const parsed = ts.getParsedCommandLineOfConfigFile(join(root, 'tsconfig.json'), {}, {
    ...ts.sys,
    onUnRecoverableConfigFileDiagnostic: () => {},
  });
  const opts = parsed?.options ?? {};
  if (!target && opts.target !== undefined) target = String(ts.ScriptTarget[opts.target] ?? opts.target).toUpperCase();
  if (!moduleKind && opts.module !== undefined) moduleKind = String(ts.ModuleKind[opts.module] ?? opts.module).toUpperCase();
}

const srcDir = join(root, 'src');
const srcFiles = listFiles(srcDir);
const hash = createHash('sha256');
for (const file of srcFiles) {
  hash.update(file.slice(root.length).replace(/\\/g, '/'));
  hash.update('\0');
  hash.update(readFileSync(file));
  hash.update('\0');
}
const srcHash = hash.digest('hex');

const tscArg = process.argv.find((arg) => arg.startsWith('--tsc='));
let tscVersion = tscArg ? tscArg.slice('--tsc='.length) : null;
if (!tscVersion) {
  const localTs = join(root, 'node_modules', 'typescript', 'package.json');
  if (existsSync(localTs)) tscVersion = JSON.parse(readFileSync(localTs, 'utf8')).version;
}

const meta = {
  schema: 'kit-build-meta/v1',
  kit: pkg.name,
  version: pkg.version,
  tsc: tscVersion,
  target: target ? target.toUpperCase() : null,
  module: moduleKind ? moduleKind.toUpperCase() : null,
  srcHash,
  srcFiles: srcFiles.length,
};

const out = join(root, 'build', '.build-meta.json');
writeFileSync(out, `${JSON.stringify(meta, null, 2)}\n`, 'utf8');
console.log(`build-meta 写入 ${out}：tsc=${meta.tsc} target=${meta.target} module=${meta.module} srcHash=${srcHash.slice(0, 12)}…`);