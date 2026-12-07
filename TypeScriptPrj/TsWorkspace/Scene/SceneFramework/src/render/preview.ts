/**
 * PBR 离屏预览需求协议 —— 引擎无关纯计算。
 *
 * 现状预览是平面着色 CPU 光栅：无 PBR 光照、无阴影、无抗锯齿、不读 normalMap，
 * 只能判拓扑与覆盖，判不了材质与表面细节。本模块只登记「一次 PBR 预览需要哪些
 * 通道与光照条件」，并核对资产已具备的通道是否满足需求；离屏 three 渲染实现属
 * RenderPost 侧重投入，这里不创建渲染器、不读 GLB、不产生像素。
 *
 * v1 未含：离屏渲染管线、阴影贴图、环境光探针、抗锯齿实现；CPU 光栅仍作为
 * 确定性结构验收兜底。
 */

/** 预览可消费的材质通道。 */
export type PreviewChannel = "albedo" | "normal" | "roughness" | "metalness" | "emissive" | "ao";

/** 预览光照模式：solid 为现有平面着色；pbr 走基于物理的光照。 */
export type PreviewLighting = "solid" | "pbr";

/** 一次离屏预览的需求声明：纯数据可 JSON 往返。 */
export interface PreviewRequirements {
  readonly lighting: PreviewLighting;
  /** 是否需要阴影。 */
  readonly shadows: boolean;
  /** 是否需要抗锯齿。 */
  readonly antialias: boolean;
  /** 需要消费的材质通道。 */
  readonly channels: readonly PreviewChannel[];
}

/** 资产侧已具备的通道能力（由解析/烘焙结果回填）。 */
export interface AssetChannels {
  readonly hasAlbedo: boolean;
  readonly hasNormal: boolean;
  readonly hasRoughness: boolean;
  readonly hasMetalness: boolean;
  readonly hasEmissive: boolean;
  readonly hasAo: boolean;
}

export interface PreviewAssessment {
  readonly satisfied: boolean;
  /** 需求中缺失的通道。 */
  readonly missing: readonly PreviewChannel[];
  /** 评估备注（如光照降级提示）。 */
  readonly notes: readonly string[];
}

/** 默认 PBR 预览需求：PBR 光照 + 阴影 + AA + 全套材质通道。 */
export const DEFAULT_PBR_PREVIEW: PreviewRequirements = {
  lighting: "pbr",
  shadows: true,
  antialias: true,
  channels: ["albedo", "normal", "roughness", "metalness", "ao"],
};

const CHANNEL_FLAG: Record<PreviewChannel, keyof AssetChannels> = {
  albedo: "hasAlbedo",
  normal: "hasNormal",
  roughness: "hasRoughness",
  metalness: "hasMetalness",
  emissive: "hasEmissive",
  ao: "hasAo",
};

/**
 * 核对资产通道是否满足预览需求。
 *
 * 只做通道对账：缺通道记入 `missing`；光照/阴影/AA 需求与资产能力不匹配时写备注，
 * 不阻断——渲染端可降级到 solid 平面着色兜底。
 */
export function assessPreview(req: PreviewRequirements, asset: AssetChannels): PreviewAssessment {
  const missing: PreviewChannel[] = [];
  const notes: string[] = [];

  for (const channel of req.channels) {
    if (!asset[CHANNEL_FLAG[channel]]) missing.push(channel);
  }

  if (req.lighting === "pbr" && missing.length > 0) {
    notes.push(`PBR 预览缺少通道: ${missing.join(", ")}；可降级 solid 平面着色兜底`);
  }
  if (req.shadows) notes.push("需要阴影渲染通道（离屏渲染端接入后生效）");
  if (req.antialias) notes.push("需要抗锯齿（离屏渲染端接入后生效）");

  return { satisfied: missing.length === 0, missing, notes };
}
