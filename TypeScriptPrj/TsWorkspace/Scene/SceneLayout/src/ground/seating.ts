/**
 * 装配体落位：一栋楼一个刚体基面，禁止逐件采样。
 *
 * 契约与规则类型见 ./types.js；纯几何助手见 ./rectUtils.js。
 */
import { SURFACE_LAYERS } from "./layers.js";
import type { LayoutPlan } from "../plan.js";
import { groundSiteOf, seatValue } from "./rectUtils.js";
import type {
  AssemblyBase,
  GroundDiagnostic,
  GroundSurface,
  SeatedAssembly,
  SeatOptions,
  SeatResult,
} from "./types.js";

export function seatAssemblies(plan: LayoutPlan, surface: GroundSurface, options: SeatOptions = {}): SeatResult {
  const diagnostics: GroundDiagnostic[] = [];
  const propsById = new Map(plan.props.map((prop) => [prop.id, prop] as const));
  const seatByProp = new Map<string, { baseY: number; localY: number }>();
  const assemblies: SeatedAssembly[] = [];

  for (const assembly of plan.assemblies ?? []) {
    const range = surface.range(assembly.rect);
    const baseY = seatValue(range, assembly.seat);
    const site = groundSiteOf(surface, assembly.rect);
    const footing = Math.max(0, baseY - site.edge.min);
    const skirt = baseY - range.min;
    // 楼板顶面：有楼面才抬一档（`SURFACE_LAYERS.deck`），没有就与基面齐平。
    // 产品拿这个数落板，读数与审计用的是同一个来源，不存在"板抬多少"的第二份解释。
    const deckTopY = baseY + (assembly.deck ? SURFACE_LAYERS.deck : 0);
    // 收口几何：声明了 `baseSkirt` 才由框架派生；深度取基础埋深，裙边高度取低侧落差，
    // 外挑取契约值。产品不在这里写常数——缺省 = 旧计划兼容（收口由产品自行决定）。
    const base: AssemblyBase | null = assembly.baseSkirt
      ? {
          depth: footing,
          overhang: assembly.baseSkirt.overhang,
          skirt,
        }
      : null;
    assemblies.push({
      id: assembly.id,
      baseY,
      range,
      edge: site.edge,
      skirt,
      footing,
      deckTopY,
      penetration: range.max - baseY,
      base,
    });
    const seen = new Set<string>();
    for (const part of assembly.parts) {
      if (!propsById.has(part.propId)) {
        diagnostics.push({
          severity: "warning",
          code: "ground/missing-part",
          message: `装配体 ${assembly.id} 的部件 ${part.propId} 不在 props 里`,
        });
        continue;
      }
      if (seen.has(part.propId)) {
        diagnostics.push({
          severity: "warning",
          code: "ground/duplicate-part",
          message: `装配体 ${assembly.id} 重复登记部件 ${part.propId}`,
        });
        continue;
      }
      seen.add(part.propId);
      seatByProp.set(part.propId, { baseY, localY: part.localY });
    }
  }

  const seatedIds = new Set(assemblies.map((assembly) => assembly.id));
  const props = plan.props.map((prop) => {
    const seat = seatByProp.get(prop.id);
    if (seat) {
      const y = seat.baseY + seat.localY;
      return y === prop.position.y ? prop : { ...prop, position: { ...prop.position, y } };
    }
    if (!options.seatLoose || prop.sit !== "ground") return prop;
    const localY = Number(prop.params.localY ?? 0) || 0;
    const y = surface.heightAt(prop.position.x, prop.position.z) + localY;
    return y === prop.position.y ? prop : { ...prop, position: { ...prop.position, y } };
  });

  return {
    plan: {
      ...plan,
      props,
      assemblies: plan.assemblies?.map((assembly) => {
        const seated = assemblies.find((item) => item.id === assembly.id);
        return seatedIds.has(assembly.id)
          ? {
              ...assembly,
              baseY: seated?.baseY ?? assembly.baseY,
              footing: seated?.footing ?? assembly.footing,
              // 收口契约随落位回写：基座深度/裙边高度以框架派生值为准。
              baseSkirt: seated?.base ?? assembly.baseSkirt,
            }
          : assembly;
      }),
    },
    assemblies,
    diagnostics,
  };
}
