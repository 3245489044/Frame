/**
 * 后处理流水线的命名句柄表。
 *
 * 命名口径：纹理句柄与 `renderTargetPolicy` 的档位字段一一对应（scene→sceneColor/sceneDepth、
 * composite、ao、vol、bloom、streak、luminance、adaptation、sunVis、ldr），
 * 只把「同一档位的语义名」写进 ctx.inputs / ctx.outputs，避免 Pass 之间再传对象引用。
 */
export const POST_HANDLES = {
  /** 场景 HDR 颜色（rtScene）。 */
  sceneColor: 'sceneColor',
  /** 场景深度（rtScene.depthTexture）。 */
  sceneDepth: 'sceneDepth',
  /** SSAO/遮蔽结果（ao → aoTmp 两次模糊后的纹理）。 */
  ao: 'ao',
  /** 体积光结果（vol → volTmp 两次模糊后的纹理）。 */
  volumetric: 'volumetric',
  /** 合成结果（SSAO + 体积光 + 场景色）。 */
  composite: 'composite',
  /** Bloom 上采样链末级。 */
  bloom: 'bloom',
  /** 拉丝（streak）结果。 */
  streak: 'streak',
  /** Bloom 最深层 mip，自适应曝光的平均亮度源。 */
  luminance: 'luminance',
  /** 自适应曝光的上一帧结果（调色采样用）。 */
  adaptation: 'adaptation',
  /** 太阳可见度通道（16×9）。 */
  sunVisibility: 'sunVisibility',
  /** 调色后的 LDR 结果。 */
  ldr: 'ldr',
} as const;

export type PostHandle = (typeof POST_HANDLES)[keyof typeof POST_HANDLES];

const POST_HANDLE_SET: ReadonlySet<string> = new Set(Object.values(POST_HANDLES));

/** 句柄是否登记在表内；用于把拼错的句柄名在接线期直接暴露。 */
export function isPostHandle(name: string): name is PostHandle {
  return POST_HANDLE_SET.has(name);
}
