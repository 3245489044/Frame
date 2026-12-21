import * as THREE from 'three';
import { GRADE_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import { POST_HANDLES } from '../core/postHandles.js';
import {
  optionalInput,
  readState,
  requireInput,
  writeOutput,
  type FrameContext,
  type PassCapabilities,
  type RenderPass,
} from '../core/renderPass.js';
import { createLensDirt } from './lensDirt.js';

/**
 * 玩法态键名（由产品层约定，RenderPost 只按键读取、不解释语义）。
 * 管线负责 clamp 到 0..1；Pass 侧缺键即安全默认 0。
 */
export const GRADE_STATE_KEYS = {
  damage: 'damage',
  lowHealth: 'lowHealth',
  ads: 'ads',
} as const;

export interface GradeFrame {
  scene: THREE.Texture;
  bloom: THREE.Texture;
  streak: THREE.Texture;
  bloomStrength: number;
  streakStrength: number;
  /** 自适应曝光上一帧结果；为 null 时关闭自动曝光（uAuto=0），只用手动曝光。 */
  adaptation: THREE.Texture | null;
  /** 太阳可见度；为 null 时按 0 处理（无光晕/眩光）。 */
  sunVisibility: THREE.Texture | null;
  time: number;
  aspect: number;
  exposure: number;
  /** @deprecated 改由 ctx.state 按 `GRADE_STATE_KEYS` 读取；字段仅保留给旧接线。 */
  damage?: number;
  lowHealth?: number;
  ads?: number;
  sunScreen: THREE.Vector2;
  sunColor: THREE.Color;
  sunStrength: number;
  /** 屏幕空间运动向量（UV），0 时不采样拖尾。 */
  motion: THREE.Vector2;
}

/**
 * 调色：AgX 混合、ACES 风格压缩、自适应曝光、太阳光晕、镜头脏污、故障/低血/开镜反馈、
 * 色差/暗角/颗粒/相机拖尾。
 *
 * 玩法反馈不再是「管线传专属字段」：本 Pass 从 `ctx.state` 按 `GRADE_STATE_KEYS` 取只读值，
 * 缺键走 0，不参与任何玩法判断。
 */
export class GradePass implements RenderPass {
  readonly name = 'grade';
  readonly capabilities: PassCapabilities = { writesHdr: false };
  enabled = true;

  readonly material: THREE.ShaderMaterial;
  private readonly dirtTex: THREE.Texture;
  private readonly ownsDirt: boolean;

  constructor(
    private readonly draw: FullscreenDraw,
    /** 可注入共享镜头脏污贴图；注入时不归本 Pass 释放。 */
    dirt?: THREE.Texture,
  ) {
    this.dirtTex = dirt ?? createLensDirt();
    this.ownsDirt = dirt === undefined;
    this.material = createFullscreenMaterial(GRADE_FRAG, {
      tScene: { value: null },
      tBloom: { value: null },
      tStreak: { value: null },
      tAdapt: { value: null },
      tDirt: { value: null },
      tSunVis: { value: null },
      uKey: { value: 0.12 },
      uMinE: { value: 0.6 },
      uMaxE: { value: 2.0 },
      uAuto: { value: 1 },
      uAgxMix: { value: 0.25 },
      uTime: { value: 0 },
      uAspect: { value: 1 },
      uBloom: { value: 0.065 },
      uStreak: { value: 0.03 },
      uCA: { value: 0.0013 },
      uVignette: { value: 0.30 },
      uDamage: { value: 0 },
      uLowHealth: { value: 0 },
      uAds: { value: 0 },
      uSaturation: { value: 1.0 },
      uExposure: { value: 1.0 },
      uSunScreen: { value: new THREE.Vector2(0.5, 0.5) },
      uSunColor: { value: new THREE.Color(0xffc08a) },
      uSunVis: { value: 0 },
      uDirt: { value: 0.1 },
      uFlare: { value: 0.16 },
      uLookPower: { value: 1.18 },
      uLookSat: { value: 1.22 },
      uMotion: { value: new THREE.Vector2(0, 0) },
    });
  }

  execute(ctx: FrameContext): void {
    if (!this.enabled) return;
    this.shade(
      {
        scene: requireInput(ctx, POST_HANDLES.composite),
        bloom: requireInput(ctx, POST_HANDLES.bloom),
        streak: requireInput(ctx, POST_HANDLES.streak),
        bloomStrength: ctx.bloomStrength,
        streakStrength: ctx.streakStrength,
        adaptation: optionalInput(ctx, POST_HANDLES.adaptation),
        sunVisibility: optionalInput(ctx, POST_HANDLES.sunVisibility),
        time: ctx.time,
        aspect: ctx.camera.aspect,
        exposure: ctx.exposure,
        damage: readState(ctx, GRADE_STATE_KEYS.damage),
        lowHealth: readState(ctx, GRADE_STATE_KEYS.lowHealth),
        ads: readState(ctx, GRADE_STATE_KEYS.ads),
        sunScreen: ctx.sunScreen,
        sunColor: ctx.sun.color,
        sunStrength: ctx.sunStrength,
        motion: ctx.motion,
      },
      ctx.targets.ldr!,
    );
    writeOutput(ctx, POST_HANDLES.ldr, ctx.targets.ldr!.texture);
  }

  /** @deprecated 走 execute(ctx)；此签名保留给旧接线。 */
  render(frame: GradeFrame, target: THREE.WebGLRenderTarget): void {
    this.shade(frame, target);
  }

  /** 无自有资源可重建；LDR 目标与脏污贴图分别由目标池/共享注册表管理。 */
  resize(): void {
    // 目标池重建即完成。
  }

  dispose(): void {
    this.material.dispose();
    if (this.ownsDirt) this.dirtTex.dispose();
  }

  private shade(frame: GradeFrame, target: THREE.WebGLRenderTarget): void {
    const grade = this.material.uniforms;
    grade.tScene.value = frame.scene;
    grade.tBloom.value = frame.bloom;
    grade.tStreak.value = frame.streak;
    grade.uBloom.value = frame.bloomStrength;
    grade.uStreak.value = frame.streakStrength;
    grade.uTime.value = frame.time;
    grade.uAspect.value = frame.aspect;
    grade.uExposure.value = frame.exposure;
    grade.uDamage.value = frame.damage ?? 0;
    grade.uLowHealth.value = frame.lowHealth ?? 0;
    grade.uAds.value = frame.ads ?? 0;
    grade.uSaturation.value = 1.0;
    grade.tAdapt.value = frame.adaptation;
    // 曝光通道被帧图裁掉时没有亮度源：关掉自动曝光，只用手动曝光值。
    grade.uAuto.value = frame.adaptation ? 1 : 0;
    grade.tDirt.value = this.dirtTex;
    grade.tSunVis.value = frame.sunVisibility;
    (grade.uSunScreen.value as THREE.Vector2).copy(frame.sunScreen);
    grade.uSunVis.value = frame.sunVisibility ? frame.sunStrength : 0;
    (grade.uSunColor.value as THREE.Color).copy(frame.sunColor);
    (grade.uMotion.value as THREE.Vector2).copy(frame.motion);
    this.draw(this.material, target);
  }
}
