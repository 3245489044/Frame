import * as THREE from 'three';
import { GRADE_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import { createLensDirt } from './lensDirt.js';

export interface GradeFrame {
  scene: THREE.Texture;
  bloom: THREE.Texture;
  streak: THREE.Texture;
  bloomStrength: number;
  streakStrength: number;
  adaptation: THREE.Texture;
  sunVisibility: THREE.Texture;
  time: number;
  aspect: number;
  exposure: number;
  damage: number;
  lowHealth: number;
  ads: number;
  sunScreen: THREE.Vector2;
  sunColor: THREE.Color;
  sunStrength: number;
  /** 屏幕空间运动向量（UV），0 时不采样拖尾。 */
  motion: THREE.Vector2;
}

export class GradePass {
  readonly material: THREE.ShaderMaterial;
  private readonly dirtTex: THREE.CanvasTexture;

  constructor(private readonly draw: FullscreenDraw) {
    this.dirtTex = createLensDirt();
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

  render(frame: GradeFrame, target: THREE.WebGLRenderTarget): void {
    const grade = this.material.uniforms;
    grade.tScene.value = frame.scene;
    grade.tBloom.value = frame.bloom;
    grade.tStreak.value = frame.streak;
    grade.uBloom.value = frame.bloomStrength;
    grade.uStreak.value = frame.streakStrength;
    grade.uTime.value = frame.time;
    grade.uAspect.value = frame.aspect;
    grade.uExposure.value = frame.exposure;
    grade.uDamage.value = frame.damage;
    grade.uLowHealth.value = frame.lowHealth;
    grade.uAds.value = frame.ads;
    grade.uSaturation.value = 1.0;
    grade.tAdapt.value = frame.adaptation;
    grade.tDirt.value = this.dirtTex;
    grade.tSunVis.value = frame.sunVisibility;
    (grade.uSunScreen.value as THREE.Vector2).copy(frame.sunScreen);
    grade.uSunVis.value = frame.sunStrength;
    (grade.uSunColor.value as THREE.Color).copy(frame.sunColor);
    (grade.uMotion.value as THREE.Vector2).copy(frame.motion);
    this.draw(this.material, target);
  }

  dispose(): void {
    this.material.dispose();
    this.dirtTex.dispose();
  }
}
