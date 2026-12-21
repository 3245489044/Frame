#!/usr/bin/env node
/**
 * 生成 Mudules 侧原语契约镜像（`primitives.generated.mjs`）。
 *
 * 真源：`src/ir/contract/rowContracts.ts`（经 build/index.js 的 `renderMudulesPrimitiveMirror` 渲染）。
 * 用法：
 *   npm run gen:contracts           # 写入 Product/Mudules/decl-prop/src/contract/primitives.generated.mjs
 *   npm run gen:contracts -- --check # 只校验是否漂移（CI / drift 测试用），不写盘
 *
 * 先 `npm run build` 再运行（脚本读 build 产物，避免另引 TS 运行时）。
 */

import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const frameworkRoot = resolve(here, "..");
const target = resolve(
  frameworkRoot,
  "../../../../../Product/Mudules/decl-prop/src/contract/primitives.generated.mjs",
);
const entry = resolve(frameworkRoot, "build/index.js");

if (!existsSync(entry)) {
  console.error(`SceneFramework 尚未构建：缺少 ${entry}，请先运行 npm run build`);
  process.exit(2);
}

const { renderMudulesPrimitiveMirror } = await import(pathToFileURL(entry).href);
const text = renderMudulesPrimitiveMirror();

if (process.argv.includes("--check")) {
  const current = existsSync(target) ? readFileSync(target, "utf8") : "";
  if (current !== text) {
    console.error(`契约镜像已漂移：${target}\n请运行 npm run gen:contracts 重新生成，禁止手改镜像。`);
    process.exit(1);
  }
  console.log(`契约镜像同步：${target}`);
  process.exit(0);
}

mkdirSync(dirname(target), { recursive: true });
writeFileSync(target, text, "utf8");
console.log(`已生成契约镜像：${target}`);