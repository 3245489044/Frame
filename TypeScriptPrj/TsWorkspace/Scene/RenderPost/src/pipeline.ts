import * as THREE from 'three';
import { qualityRank, type Quality } from './quality.js';
import type { PlanarReflectionSink } from './planarReflection.js';
import { QUAD_VERT, SUNVIS_FRAG } from './shaders/index.js';
import { RenderTargetPool, type RenderTargets } from './core/renderTargetPool.js';
import { BloomPass } from './passes/bloomPass.js';
import { CompositePass } from './passes/compositePass.js';
import { DepthBlurPass } from './passes/depthBlurPass.js';
import { ExposurePass } from './passes/exposurePass.js';
import { FinalPass } from './passes/finalPass.js';
import { GradePass } from './passes/gradePass.js';
import { SsaoPass } from './passes/ssaoPass.js';
import { VolumetricPass } from './passes/volumetricPass.js';
import { msaaSamples, planarReflectionScale } from './core/renderTargetPolicy.js';

/**
 * Saltline 风格 HDR 后处理管线：
 * scene(HDR) → SSAO → 体积光 → 合成 → Bloom/Streak → 调色 → FXAA/颗粒 → 画布
 */

export interface PostState {
  damage: number;
  lowHealth: number;
  ads: number;
}

export class PostPipeline {
  private readonly quadScene = new THREE.Scene();
  private readonly quadCam = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
  private readonly quad: THREE.Mesh;
  private readonly quadInitialMaterial: THREE.MeshBasicMaterial;

  private resources!: RenderTargets;
  private readonly rtPool: RenderTargetPool;
  private adaptIndex = 0;

  private get rtScene(): THREE.WebGLRenderTarget { return this.resources.scene; }
  private get rtComposite(): THREE.WebGLRenderTarget { return this.resources.composite; }
  private get rtLdr(): THREE.WebGLRenderTarget { return this.resources.ldr; }
  /** @internal */ get rtDown(): THREE.WebGLRenderTarget[] { return this.resources.down; }
  /** @internal */ get rtUp(): THREE.WebGLRenderTarget[] { return this.resources.up; }
  /** @internal */ get rtStreakA(): THREE.WebGLRenderTarget { return this.resources.streakA; }
  /** @internal */ get rtStreakB(): THREE.WebGLRenderTarget { return this.resources.streakB; }
  private get rtReflect(): THREE.WebGLRenderTarget { return this.resources.reflect; }
  private get rtSunVis(): THREE.WebGLRenderTarget { return this.resources.sunVis; }
  private get rtAdaptA(): THREE.WebGLRenderTarget { return this.resources.adaptA; }
  private get rtAdaptB(): THREE.WebGLRenderTarget { return this.resources.adaptB; }
  /** @internal */ get matSsao(): THREE.ShaderMaterial { return this.ssaoPass.material; }
  /** @internal */ get matBlur(): THREE.ShaderMaterial { return this.blurPass.material; }
  /** @internal */ get matVol(): THREE.ShaderMaterial { return this.volumetricPass.material; }
  /** @internal */ get matComposite(): THREE.ShaderMaterial { return this.compositePass.material; }
  /** @internal */ get matAdapt(): THREE.ShaderMaterial { return this.exposurePass.material; }
  /** @internal */ get matDown(): THREE.ShaderMaterial { return this.bloomPass.downMaterial; }
  /** @internal */ get matUp(): THREE.ShaderMaterial { return this.bloomPass.upMaterial; }
  /** @internal */ get matStreak(): THREE.ShaderMaterial { return this.bloomPass.streakMaterial; }
  /** @internal */ get matGrade(): THREE.ShaderMaterial { return this.gradePass.material; }
  /** @internal */ get matFinal(): THREE.ShaderMaterial { return this.finalPass.material; }

  private readonly mirrorCam = new THREE.PerspectiveCamera();
  private readonly tmpRefPos = new THREE.Vector3();
  private readonly tmpRefFwd = new THREE.Vector3();
  private readonly tmpRefUp = new THREE.Vector3();
  private readonly tmpRefTarget = new THREE.Vector3();

  private readonly ssaoPass: SsaoPass;
  private readonly blurPass: DepthBlurPass;
  private readonly volumetricPass: VolumetricPass;
  private readonly compositePass: CompositePass;
  private readonly exposurePass: ExposurePass;
  private readonly matSunVis: THREE.ShaderMaterial;
  private readonly bloomPass: BloomPass;
  private readonly gradePass: GradePass;
  private readonly finalPass: FinalPass;

  private width = 1;
  private height = 1;
  private hdr: boolean;
  private readonly webgl2: boolean;
  private quality: Quality;
  private exposure = 1.0;
  private frame = 0;
  /** 参考 quality.planar：high 1 / medium 0.5 / low 0。 */
  private planarScale = 1;
  private readonly tmpSunDir = new THREE.Vector3();
  private readonly tmpCamPos = new THREE.Vector3();
  private readonly tmpSunNdc = new THREE.Vector3();
  private readonly tmpSunScreen = new THREE.Vector2();
  private readonly tmpCamFwd = new THREE.Vector3();
  private readonly prevCamQuat = new THREE.Quaternion();
  private readonly tmpCamQuat = new THREE.Quaternion();
  private readonly tmpCamEuler = new THREE.Euler();
  private readonly motion = new THREE.Vector2();
  private hasPrevCam = false;
  private motionBlur = 0;

  constructor(
    private readonly renderer: THREE.WebGLRenderer,
    readonly scene: THREE.Scene,
    readonly camera: THREE.PerspectiveCamera,
    readonly viewCamera: THREE.PerspectiveCamera,
    private readonly sun: THREE.DirectionalLight,
    /**
     * 地面平面反射写入口；为 null 时整段跳过平面反射。
     * 由调用方拥有（材质侧），管线只写不建。
     */
    private readonly reflection: PlanarReflectionSink | null = null,
  ) {
    this.quadInitialMaterial = new THREE.MeshBasicMaterial();
    this.quad = new THREE.Mesh(this.makeQuadGeometry(), this.quadInitialMaterial);
    this.quadScene.add(this.quad);

    const gl = this.renderer.getContext();
    const webgl2 = gl instanceof WebGL2RenderingContext;
    this.webgl2 = webgl2;
    this.hdr = webgl2
      ? !!gl.getExtension('EXT_color_buffer_float') || !!gl.getExtension('EXT_color_buffer_half_float')
      : false;
    this.rtPool = new RenderTargetPool(this.hdr, webgl2);

    const draw = (material: THREE.ShaderMaterial, target: THREE.WebGLRenderTarget | null): void => {
      this.pass(material, target);
    };
    this.blurPass = new DepthBlurPass(draw);
    this.ssaoPass = new SsaoPass(draw);
    this.volumetricPass = new VolumetricPass(draw);
    this.compositePass = new CompositePass(draw);
    this.exposurePass = new ExposurePass(draw);

    this.matSunVis = this.makeMat(SUNVIS_FRAG, {
      tShadow: { value: null },
      uShadowMatrix: { value: new THREE.Matrix4() },
      uCamPos: { value: new THREE.Vector3() },
      uSunDir: { value: new THREE.Vector3(0, 1, 0) },
      uHasShadow: { value: 0 },
    });
    this.bloomPass = new BloomPass(draw);
    this.gradePass = new GradePass(draw);
    this.finalPass = new FinalPass(draw);

    this.quality = 'high';
    this.setSize(1, 1);
  }

  private makeQuadGeometry(): THREE.BufferGeometry {
    const geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.Float32BufferAttribute([-1, -1, 0, 3, -1, 0, -1, 3, 0], 3));
    geo.setAttribute('uv', new THREE.Float32BufferAttribute([0, 0, 2, 0, 0, 2], 2));
    return geo;
  }

  private makeMat(fragmentShader: string, uniforms: Record<string, THREE.IUniform>): THREE.ShaderMaterial {
    return new THREE.ShaderMaterial({
      vertexShader: QUAD_VERT,
      fragmentShader,
      uniforms,
      depthTest: false,
      depthWrite: false,
      toneMapped: false,
    });
  }

  setSize(width: number, height: number): void {
    const w = Math.max(2, Math.floor(width));
    const h = Math.max(2, Math.floor(height));
    if (w === this.width && h === this.height) return;
    this.width = w;
    this.height = h;

    this.resources = this.rtPool.rebuild(w, h, this.quality);
    this.adaptIndex = 0;
  }


  setQuality(quality: Quality): void {
    if (quality === this.quality) return;
    const prevSamples = msaaSamples(this.quality, this.webgl2);
    const prevPlanar = this.planarScale;
    this.quality = quality;
    this.planarScale = planarReflectionScale(quality);
    // 采样数或反射分辨率变化都必须重建 RT。
    if (msaaSamples(quality, this.webgl2) !== prevSamples || this.planarScale !== prevPlanar) {
      const w = this.width;
      const h = this.height;
      this.width = 0;
      this.height = 0;
      this.setSize(w, h);
    }
  }

  setExposure(exposure: number): void {
    this.exposure = exposure;
  }

  private pass(mat: THREE.ShaderMaterial, target: THREE.WebGLRenderTarget | null): void {
    this.quad.material = mat;
    this.renderer.setRenderTarget(target);
    this.renderer.render(this.quadScene, this.quadCam);
  }

  /** 平面反射：镜像相机渲染一次场景，供地面水洼按投影坐标采样。 */
  private renderReflection(cam: THREE.PerspectiveCamera): void {
    const sink = this.reflection;
    if (!sink || this.planarScale <= 0 || !this.hdr) {
      if (sink) sink.uReflectOn.value = 0;
      return;
    }
    const hidden: THREE.Object3D[] = [];
    this.scene.traverse((o) => {
      if ((o.userData.noReflect || o.userData.weapon) && o.visible) {
        o.visible = false;
        hidden.push(o);
      }
    });
    for (const child of cam.children) {
      if (child.visible && child.type !== 'Light') {
        child.visible = false;
        hidden.push(child);
      }
    }

    cam.updateMatrixWorld();
    this.tmpRefPos.setFromMatrixPosition(cam.matrixWorld);
    this.tmpRefFwd.set(0, 0, -1).applyQuaternion(cam.quaternion);
    this.tmpRefUp.set(0, 1, 0).applyQuaternion(cam.quaternion);
    this.mirrorCam.position.set(this.tmpRefPos.x, -this.tmpRefPos.y, this.tmpRefPos.z);
    this.tmpRefFwd.y *= -1;
    this.tmpRefUp.y *= -1;
    this.mirrorCam.up.copy(this.tmpRefUp);
    this.tmpRefTarget.copy(this.mirrorCam.position).add(this.tmpRefFwd);
    this.mirrorCam.lookAt(this.tmpRefTarget);
    this.mirrorCam.fov = cam.fov;
    this.mirrorCam.aspect = cam.aspect;
    this.mirrorCam.near = cam.near;
    this.mirrorCam.far = cam.far;
    this.mirrorCam.updateProjectionMatrix();
    this.mirrorCam.updateMatrixWorld();
    sink.uMirrorVP.value
      .copy(this.mirrorCam.projectionMatrix)
      .multiply(this.mirrorCam.matrixWorldInverse);

    this.renderer.setRenderTarget(this.rtReflect);
    this.renderer.clear();
    this.renderer.render(this.scene, this.mirrorCam);

    for (const o of hidden) o.visible = true;
    sink.tReflect.value = this.rtReflect.texture;
    sink.uReflectOn.value = 1;
  }

  /** 0 关闭，1 正常强度；只影响调色阶段的相机拖尾。 */
  setMotionBlur(strength: number): void {
    this.motionBlur = Math.max(0, Math.min(1, strength));
    if (this.motionBlur === 0) this.motion.set(0, 0);
  }

  render(dt: number, time: number, state: PostState): void {
    const hdrScene = this.scene;
    const cam = this.camera;
    const aspect = cam.aspect;

    // 0. 平面反射（阴影贴图也在这里更新，主渲染复用）
    // 参考：阴影按质量隔帧刷新，静态场景下省掉大量重复绘制。
    this.frame++;
    const rank = qualityRank(this.quality);
    // test/low 每 4 帧、medium 每 3 帧、high 每 2 帧、ultra 每帧刷新阴影。
    const shadowInterval = rank >= 4 ? 1 : rank === 3 ? 2 : rank === 2 ? 3 : 4;
    this.renderer.shadowMap.needsUpdate = this.frame < 2 || this.frame % shadowInterval === 0;
    this.renderReflection(cam);

    // 1. 场景 → HDR
    this.renderer.setRenderTarget(this.rtScene);
    this.renderer.clear();
    this.renderer.render(hdrScene, cam);
    const depth = this.rtScene.depthTexture;
    this.ssaoPass.updateProjection(cam);

    const useAo = rank >= 2;
    let aoTexture: THREE.Texture | null = null;
    const useVol = rank >= 2 && this.hdr && !!this.sun.shadow.map;

    // 2. SSAO
    if (useAo) {
      aoTexture = this.ssaoPass.render(cam, depth, this.resources, this.blurPass);
    }

    // 3. 体积光
    const shadowMap = this.sun.shadow.map;
    let volTexture: THREE.Texture | null = null;
    if (useVol && shadowMap) {
      volTexture = this.volumetricPass.render(
        cam,
        this.sun,
        depth,
        shadowMap,
        this.resources,
        this.blurPass,
      );
    }

    // 3.5 武器层：所有世界深度消费者完成后再清深度，避免污染 SSAO/体积光。
    this.renderer.setRenderTarget(this.rtScene);
    this.renderer.autoClear = false;
    this.renderer.clearDepth();
    this.renderer.render(hdrScene, this.viewCamera);
    this.renderer.autoClear = true;

    // 4. 合成
    this.compositePass.render(
      this.rtScene.texture,
      aoTexture,
      useAo,
      volTexture,
      useVol && !!shadowMap,
      this.rtComposite,
    );

    // 5. Bloom
    const useBloom = rank >= 2;
    const bloom = this.bloomPass.render(useBloom, this.resources, this.rtComposite);

    // 5.4 太阳可见度通道（阴影贴图沿太阳方向步进）
    const shadowVis = this.sun.shadow.map;
    const sv = this.matSunVis.uniforms;
    sv.tShadow.value = shadowVis ? shadowVis.texture : null;
    (sv.uShadowMatrix.value as THREE.Matrix4).copy(this.sun.shadow.matrix);
    const visCamPos = this.tmpCamPos.setFromMatrixPosition(cam.matrixWorld);
    (sv.uCamPos.value as THREE.Vector3).copy(visCamPos);
    const visSunDir = this.tmpSunDir.copy(this.sun.position).normalize();
    (sv.uSunDir.value as THREE.Vector3).copy(visSunDir);
    sv.uHasShadow.value = shadowVis ? 1 : 0;
    this.pass(this.matSunVis, this.rtSunVis);

    // 5.5 自适应曝光：从最深层 mip 读平均亮度，按 tau=1.5s 收敛
    const lumSrc = bloom.luminance;
    const prevAdapt = this.adaptIndex === 0 ? this.rtAdaptA : this.rtAdaptB;
    const nextAdapt = this.adaptIndex === 0 ? this.rtAdaptB : this.rtAdaptA;
    this.exposurePass.render(dt, prevAdapt, nextAdapt, lumSrc, this.rtSunVis.texture);
    this.adaptIndex = 1 - this.adaptIndex;

    // 6. 调色
    // 相机角速度近似成屏幕位移；只做单向拖尾，静止时完全关闭。
    if (this.hasPrevCam && this.motionBlur > 0) {
      this.tmpCamQuat.copy(this.prevCamQuat).invert().multiply(cam.quaternion);
      this.tmpCamEuler.setFromQuaternion(this.tmpCamQuat, 'YXZ');
      const targetX = THREE.MathUtils.clamp(-this.tmpCamEuler.y * 0.18, -0.03, 0.03);
      const targetY = THREE.MathUtils.clamp(this.tmpCamEuler.x * 0.18, -0.03, 0.03);
      this.motion.x += (targetX - this.motion.x) * 0.55;
      this.motion.y += (targetY - this.motion.y) * 0.55;
    } else {
      this.motion.set(0, 0);
    }
    this.prevCamQuat.copy(cam.quaternion);
    this.hasPrevCam = true;
    // 太阳屏幕位置与可见度（供 flare / lens dirt）
    this.tmpSunDir.copy(this.sun.position).normalize();
    this.tmpCamPos.setFromMatrixPosition(cam.matrixWorld);
    this.tmpSunNdc.copy(this.tmpCamPos).addScaledVector(this.tmpSunDir, 600).project(cam);
    this.tmpCamFwd.set(0, 0, -1).applyQuaternion(cam.quaternion);
    const facing = Math.max(0, this.tmpCamFwd.dot(this.tmpSunDir));
    const onScreen =
      this.tmpSunNdc.z < 1 &&
      Math.abs(this.tmpSunNdc.x) < 1.15 &&
      Math.abs(this.tmpSunNdc.y) < 1.15;
    this.gradePass.render({
      scene: this.rtComposite.texture,
      bloom: bloom.bloom,
      streak: bloom.streak,
      bloomStrength: bloom.strength,
      streakStrength: bloom.streakStrength,
      adaptation: prevAdapt.texture,
      sunVisibility: this.rtSunVis.texture,
      time,
      aspect,
      exposure: this.exposure,
      damage: THREE.MathUtils.clamp(state.damage, 0, 1),
      lowHealth: THREE.MathUtils.clamp(state.lowHealth, 0, 1),
      ads: THREE.MathUtils.clamp(state.ads, 0, 1),
      sunScreen: this.tmpSunScreen.set(
        this.tmpSunNdc.x * 0.5 + 0.5,
        this.tmpSunNdc.y * 0.5 + 0.5,
      ),
      sunColor: this.sun.color,
      sunStrength: onScreen ? Math.pow(facing, 1.5) : 0,
      motion: this.motion,
    }, this.rtLdr);

    // 7. FXAA / 颗粒 → 画布
    this.finalPass.render(this.rtLdr.texture, this.width, this.height, time);
  }

  dispose(): void {
    this.rtPool.dispose();
    this.quad.geometry.dispose();
    this.quadInitialMaterial.dispose();
    this.ssaoPass.dispose();
    this.blurPass.dispose();
    this.volumetricPass.dispose();
    this.compositePass.dispose();
    this.bloomPass.dispose();
    this.exposurePass.dispose();
    this.matSunVis.dispose();
    this.gradePass.dispose();
    this.finalPass.dispose();
  }
}
