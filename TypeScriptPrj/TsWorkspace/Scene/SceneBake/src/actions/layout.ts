/**
 * 资产目录布局：把资产名（id）解析到它的 work 目录。
 *
 * 布局的唯一真源是 out/taxonomy.json（schema asset-taxonomy/v2）里的 index 平表，
 * 每条形如 `{ id, path }`，path 是 `<domain>/<subtype>`。由此得到两级目录：
 *
 *   out/work/<domain>/<subtype>/<id>/
 *
 * 这样桶数是分类数量（当前 6 个域、19 个子类），不随件数线性膨胀；
 * 规格差异（20ft/40ft/高柜）留在分类文件里，不再往目录里加层。
 *
 * 退化规则：分类文件缺失、损坏，或某件还没分类时，退回扁平布局
 * `out/work/<id>`。新配方在进分类表之前仍然能烘，不会因为没分类而被挡住。
 */
import { join, resolve } from "node:path";
import { exists, readJson } from "../io.js";

export interface AssetClass {
  readonly domain: string;
  readonly subtype: string;
  readonly group?: string;
}

interface TaxonomyIndexEntry {
  readonly id?: string;
  readonly path?: string;
  readonly group?: string;
}

interface TaxonomyDoc {
  readonly schema?: string;
  readonly index?: readonly TaxonomyIndexEntry[];
}

const LAYOUT_FILE = "taxonomy.json";
const cache = new Map<string, Map<string, AssetClass>>();

function loadClasses(outDir: string): Map<string, AssetClass> {
  const cached = cache.get(outDir);
  if (cached) return cached;

  const classes = new Map<string, AssetClass>();
  const file = join(outDir, LAYOUT_FILE);
  if (exists(file)) {
    try {
      const doc = readJson<TaxonomyDoc>(file);
      for (const entry of doc.index ?? []) {
        const id = entry.id;
        const path = entry.path;
        if (!id || typeof path !== "string" || path.length === 0) continue;
        const parts = path.split("/").filter((part) => part.length > 0);
        if (parts.length < 2) continue;
        const domain = parts[0] as string;
        const subtype = parts[1] as string;
        classes.set(id, {
          domain,
          subtype,
          ...(entry.group ? { group: entry.group } : {}),
        });
      }
    } catch {
      /* 分类文件损坏不阻断构建：整批退回扁平布局，问题在 catalog 侧暴露。 */
    }
  }

  cache.set(outDir, classes);
  return classes;
}

/** 取某件的分类；未分类返回 null（调用方按需降级）。 */
export function assetClassOf(outDir: string, name: string): AssetClass | null {
  return loadClasses(resolve(outDir)).get(name) ?? null;
}

/** 某件的 work 目录：已分类走两级桶，未分类走扁平桶。 */
export function itemWorkDir(outDir: string, name: string): string {
  const root = resolve(outDir);
  const cls = loadClasses(root).get(name);
  if (!cls) return join(root, "work", name);
  return join(root, "work", cls.domain, cls.subtype, name);
}
