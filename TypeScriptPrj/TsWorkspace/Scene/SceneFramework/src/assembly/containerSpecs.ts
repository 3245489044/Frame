/**
 * 集装箱族的规格目录（生成文件，勿手改）。
 *
 * 只有这一类需要目录：它的参数是标称口径（6.06 m 而不是包围盒 6.19 m），
 * 无法从几何反推；其余族的参数都由包围盒实测反推，不存目录。
 */
import type { ParamValues } from "./archetypeRuntime.js";

export interface LibrarySpec {
  id: string;
  group: string;
  seed: number;
  params: ParamValues;
}

export const CONTAINER_SPECS: LibrarySpec[] = [
  { id: "prop_container_dry_10", group: "container_dry", seed: 2026120800, params: { span: 2.99, height: 2.59, palette: "steel" } },
  { id: "prop_container_dry_20", group: "container_dry", seed: 2026120801, params: { span: 6.06, height: 2.59, palette: "steel" } },
  { id: "prop_container_dry_40", group: "container_dry", seed: 2026120802, params: { span: 12.19, height: 2.59, palette: "steel" } },
  { id: "prop_container_dry_45", group: "container_dry", seed: 2026120803, params: { span: 13.72, height: 2.59, palette: "steel" } },
  { id: "prop_container_dry_40hc", group: "container_dry", seed: 2026120804, params: { span: 12.19, height: 2.89, palette: "steel" } },
  { id: "prop_container_dry_20b", group: "container_dry", seed: 2026120805, params: { span: 6.06, height: 2.59, palette: "blue" } },
  { id: "prop_container_dry_40r", group: "container_dry", seed: 2026120806, params: { span: 12.19, height: 2.59, palette: "red" } },
  { id: "prop_container_dry_40g", group: "container_dry", seed: 2026120807, params: { span: 12.19, height: 2.59, palette: "green" } },
  { id: "prop_container_dry_20y", group: "container_dry", seed: 2026120808, params: { span: 6.06, height: 2.59, palette: "yellow" } },
  { id: "prop_container_dry_40o", group: "container_dry", seed: 2026120809, params: { span: 12.19, height: 2.59, palette: "orange" } },
  { id: "prop_container_dry_20w", group: "container_dry", seed: 2026120810, params: { span: 6.06, height: 2.59, palette: "white" } },
  { id: "prop_container_dry_10b", group: "container_dry", seed: 2026120811, params: { span: 2.99, height: 2.59, palette: "blue" } },
  { id: "prop_container_reefer_20", group: "container_reefer", seed: 2026120812, params: { span: 6.06, height: 2.59, palette: "white" } },
  { id: "prop_container_reefer_40", group: "container_reefer", seed: 2026120813, params: { span: 12.19, height: 2.89, palette: "white" } },
  { id: "prop_container_reefer_40g", group: "container_reefer", seed: 2026120814, params: { span: 12.19, height: 2.89, palette: "green" } },
  { id: "prop_container_reefer_20b", group: "container_reefer", seed: 2026120815, params: { span: 6.06, height: 2.59, palette: "blue" } },
  { id: "prop_container_reefer_40b", group: "container_reefer", seed: 2026120816, params: { span: 12.19, height: 2.89, palette: "blue" } },
  { id: "prop_container_reefer_45r", group: "container_reefer", seed: 2026120817, params: { span: 13.72, height: 2.89, palette: "red" } },
  { id: "prop_container_reefer_30", group: "container_reefer", seed: 2026120818, params: { span: 9, height: 2.59, palette: "white" } },
  { id: "prop_container_reefer_20w", group: "container_reefer", seed: 2026120819, params: { span: 6, height: 2.59, palette: "white" } },
  { id: "prop_container_open_20", group: "container_open", seed: 2026120820, params: { span: 6.06, height: 2.59, palette: "steel" } },
  { id: "prop_container_open_40", group: "container_open", seed: 2026120821, params: { span: 12.19, height: 2.59, palette: "blue" } },
  { id: "prop_container_open_40g", group: "container_open", seed: 2026120822, params: { span: 12.19, height: 2.59, palette: "green" } },
  { id: "prop_container_open_20y", group: "container_open", seed: 2026120823, params: { span: 6.06, height: 2.59, palette: "yellow" } },
  { id: "prop_container_open_45", group: "container_open", seed: 2026120824, params: { span: 13.72, height: 2.89, palette: "steel" } },
  { id: "prop_container_open_30", group: "container_open", seed: 2026120825, params: { span: 9, height: 2.59, palette: "blue" } },
  { id: "prop_container_open_20w", group: "container_open", seed: 2026120826, params: { span: 6, height: 2.59, palette: "white" } },
  { id: "prop_container_flat_20", group: "container_flat", seed: 2026120827, params: { span: 6.06, height: 2.59, palette: "steel" } },
  { id: "prop_container_flat_40", group: "container_flat", seed: 2026120828, params: { span: 12.19, height: 2.59, palette: "steel" } },
  { id: "prop_container_flat_40g", group: "container_flat", seed: 2026120829, params: { span: 12.19, height: 2.59, palette: "green" } },
  { id: "prop_container_flat_20r", group: "container_flat", seed: 2026120830, params: { span: 6.06, height: 2.59, palette: "red" } },
  { id: "prop_container_flat_45", group: "container_flat", seed: 2026120831, params: { span: 13.72, height: 2.59, palette: "blue" } },
  { id: "prop_container_flat_30", group: "container_flat", seed: 2026120832, params: { span: 9, height: 2.59, palette: "blue" } },
  { id: "prop_container_flat_40w", group: "container_flat", seed: 2026120833, params: { span: 12, height: 2.59, palette: "white" } },
  { id: "prop_container_tank_20", group: "container_tank", seed: 2026120834, params: { span: 6.06, radius: 1.05 } },
  { id: "prop_container_tank_20s", group: "container_tank", seed: 2026120835, params: { span: 6.06, radius: 0.86 } },
  { id: "prop_container_tank_40", group: "container_tank", seed: 2026120836, params: { span: 12.19, radius: 1.05 } },
  { id: "prop_container_tank_40s", group: "container_tank", seed: 2026120837, params: { span: 12.19, radius: 0.86 } },
  { id: "prop_container_tank_30", group: "container_tank", seed: 2026120838, params: { span: 9, radius: 1.05 } },
  { id: "prop_container_tank_20l", group: "container_tank", seed: 2026120839, params: { span: 6, radius: 0.9 } },
];
