/**
 * 生成物边界：SceneBake 写出的任何文件都必须落在「构建根」下，源码树里别处一律不许落。
 *
 * 为什么判据必须在框架里，而不是在脚本里约定：
 * batch 清单里的 modelsDir 是相对**清单文件所在目录**解析的（与 item.recipe 同一基准）。
 * 一份住在 recipes\ 里的清单写 `"modelsDir": "."`，就会把上千个 .glb 直接铺进 recipes\，
 * 而同一批的 outDir 仍然是 BuildOutput —— 每一步的返回码都是 success，report.json 里
 * 也没有任何一条 issue，从调用方看「什么都没错」。所以边界只能判在写路径上：
 * 每个 action 在解析出目标路径之后、动手之前自检。
 *
 * 合法落点（按顺序判定，命中即止）：
 * 1. 显式声明的构建根 `SCENE_BUILD_ROOT`（绝对路径，多个用 `;` 分隔）——附加合法根，不替换默认判据：
 *    只在测试台（CentralTest 的 out/ 各套件都写在仓库里）或导出副本（没有 .git）里声明；
 * 2. 路径在某个 git 工作树内（向上能找到 .git）：必须有一个名为 `BuildOutput` 的祖先目录；
 * 3. 路径不在任何 git 工作树内（系统临时目录、外部盘）：放行 —— 临时信封与 mkdtemp 走这条，永不入库。
 *
 * 判据只谈「写」，不谈「读」：配方、基线、旧 .glb 从哪里读都合法。
 */
import { existsSync } from "node:fs";
import { basename, dirname, isAbsolute, join, resolve } from "node:path";
import { SceneBakeError } from "../errors.js";

/** 构建根的目录名：仓库约定 = 模块根下唯一一个 BuildOutput。 */
export const BUILD_ROOT_DIR_NAME = "BuildOutput";

/** 显式声明的附加构建根（`;` 分隔的绝对路径）：只给测试台/导出副本用，产品调用不设。 */
export const BUILD_ROOT_ENV = "SCENE_BUILD_ROOT";

const HINT = [
  "生成物只能落在 BuildOutput 下（模块根\\BuildOutput）。",
  "最常见成因：batch 清单里的 modelsDir 相对清单文件所在目录解析，清单住在 recipes\\ 时写 \".\" 就会把模型铺进 recipes\\。",
  "正确写法：清单放 BuildOutput\\manifests\\ 并写 \"modelsDir\": \"../models\"；或直接把 modelsDir 写成 \"../BuildOutput/models\"。",
].join("\n");

function normalize(path: string): string {
  return resolve(path).replace(/\\/g, "/").replace(/\/+$/, "");
}

/** target 是否就是 root 或落在 root 下面（Windows 路径不区分大小写）。 */
function isUnder(root: string, target: string): boolean {
  const normalizedRoot = normalize(root).toLowerCase();
  const normalizedTarget = normalize(target).toLowerCase();
  return normalizedTarget === normalizedRoot || normalizedTarget.startsWith(`${normalizedRoot}/`);
}

/** 从 path 自身向上逐级找第一个满足 predicate 的祖先目录。 */
function findAncestor(path: string, predicate: (dir: string) => boolean): string | null {
  let dir = resolve(path);
  for (;;) {
    if (predicate(dir)) return dir;
    const parent = dirname(dir);
    if (parent === dir) return null;
    dir = parent;
  }
}

function isBuildRootDir(dir: string): boolean {
  return basename(dir).toLowerCase() === BUILD_ROOT_DIR_NAME.toLowerCase();
}

/** 包含 path 的 git 工作树根；不在工作树内返回 null（临时目录/外部盘）。 */
function workTreeRootOf(path: string): string | null {
  return findAncestor(path, (dir) => existsSync(join(dir, ".git")));
}

/** 解析附加构建根；相对路径一律判配置错误（避免"相对于哪"再引入一个隐式基准）。 */
function declaredRoots(): string[] {
  const raw = process.env[BUILD_ROOT_ENV];
  if (raw === undefined || raw.trim().length === 0) return [];
  const roots = raw
    .split(";")
    .map((entry) => entry.trim())
    .filter((entry) => entry.length > 0);
  for (const root of roots) {
    if (!isAbsolute(root)) {
      throw new SceneBakeError(
        "boundary/override-invalid",
        `${BUILD_ROOT_ENV} 里每一项都必须是绝对路径，当前有: ${root}`,
        { env: BUILD_ROOT_ENV, value: raw },
      );
    }
  }
  return roots.map((root) => resolve(root));
}

/**
 * 判一个「要写出去」的路径是否合法；不合法直接抛 `boundary/*`。
 * `what` 是参数名（outDir / modelsDir / modelPath / workDir / outPath），用于把报错指回调用方。
 */
export function assertOutputPath(target: string | undefined | null, what: string): void {
  if (target === undefined || target === null || target.length === 0) return;
  const resolved = resolve(target);

  const declared = declaredRoots();
  if (declared.some((root) => isUnder(root, resolved))) return;

  const workTree = workTreeRootOf(resolved);
  // 不在任何工作树内：临时目录 / 外部盘，属于合法草稿区（永不入库）。
  if (workTree === null) return;

  const buildRoot = findAncestor(resolved, isBuildRootDir);
  if (buildRoot !== null) return;

  throw outOfBounds(what, resolved, workTree, `工作树 ${workTree} 内没有 ${BUILD_ROOT_DIR_NAME} 祖先目录`);
}

function outOfBounds(what: string, target: string, root: string, reason: string): SceneBakeError {
  return new SceneBakeError(
    "boundary/inside-source-tree",
    `${what} 越界：${target}\n${reason}\n${HINT}`,
    { what, path: target, root },
  );
}

/** 供报告/文档用：这个路径命中的构建根（附加根优先），无法确定时返回 null，不做推断。 */
export function buildRootOf(target: string): string | null {
  const declared = declaredRoots();
  const hit = declared.find((root) => isUnder(root, target));
  if (hit !== undefined) return hit;
  return findAncestor(target, isBuildRootDir);
}
