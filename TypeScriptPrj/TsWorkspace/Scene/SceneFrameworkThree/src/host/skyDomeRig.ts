/**
 * 程序化天空穹顶部件。
 *
 * 持有：天空球面网格 + ShaderMaterial + 256² 噪声贴图；按档位应用天顶 / 地平线 / 云量 /
 * 脚下云海；可一次性把当前天空以 `uEnv=1` 烘成 PMREM 环境贴图。
 *
 * 边界：不解析 URL、不持有调色板默认值（太阳方向 / 颜色 / 档位数值由宿主注入）；
 * 体积光通道、太阳强度属宿主后处理 / 直射光策略，本部件不触碰。
 */
import * as THREE from 'three';
import { createFallbackEnvironment } from './environmentFallback.js';

/**
 * 天空档位：云量 + 天顶/地平线三色 + 脚下云海权重。
 *
 * 颜色也进档位而不是写死在 shader 里：空岛是白天高处（天顶淡蓝、地平线桃粉），
 * 陆上是黄昏低地，同一组常数喂不出两种构图。
 */
export interface SkyProfile {
  readonly deckLo: number;
  readonly deckHi: number;
  readonly lowerWarm: number;
  readonly zenith: readonly [number, number, number];
  readonly horizon: readonly [number, number, number];
  readonly horizonAway: readonly [number, number, number];
  /** 天空 IBL 的强度：环境贴图是从同一份天空烘出来的，强度也跟着档位走。 */
  readonly envIntensity: number;
  /**
   * 后处理的体积光通道：默认开（地面场次靠它出雾中光柱）。
   * 白天高空这张图要"透明"的空气透视，得关掉。本部件不消费该字段，交由宿主后处理读取。
   */
  readonly volumetric?: boolean;
  /**
   * 太阳强度（直射光的绝对值）。不填 = 宿主默认太阳强度。
   * 本部件不消费该字段，交由宿主太阳 rig 读取。
   */
  readonly sunIntensity?: number;
}

/** 天空部件装配选项。 */
export interface SkyDomeRigOptions {
  /** 太阳方向（单位向量，部件内克隆）。 */
  readonly sunDir: THREE.Vector3;
  /** 太阳颜色。 */
  readonly sunColor: THREE.Color;
  /** 初始天空档位。 */
  readonly profile: SkyProfile;
  /** 是否在构造期烘焙环境贴图（能力位 `skyEnvironmentBake`）。 */
  readonly bakeEnvironment: boolean;
}

const SKY_VERT = /* glsl */ `
varying vec3 vDir;
void main() {
  vDir = position;
  vec4 p = projectionMatrix * vec4(mat3(viewMatrix) * position, 1.0);
  gl_Position = p.xyww;
}
`;

const SKY_FRAG = /* glsl */ `
// SALTLINE_SKY
precision highp float;
varying vec3 vDir;
uniform float uTime, uEnv, uFlash;
uniform vec3 uFlashDir;
uniform sampler2D tNoise;
float n2(vec2 p){ vec2 i = floor(p), f = fract(p); f = f*f*(3.0-2.0*f); return texture2D(tNoise, (i + f + 0.5) / 256.0).r; }
float fbm5(vec2 p){ float a = 0.5, s = 0.0; for (int i = 0; i < 5; i++){ s += a * n2(p); p = mat2(1.6, 1.2, -1.2, 1.6) * p + 17.3; a *= 0.5; } return s / 0.96875; }
float fbm3(vec2 p){ float a = 0.5, s = 0.0; for (int i = 0; i < 3; i++){ s += a * n2(p); p = mat2(1.6, 1.2, -1.2, 1.6) * p + 17.3; a *= 0.5; } return s / 0.875; }
uniform vec3 uSunDir, uZen, uHor, uHorAway, uSunCol;
/**
 * 云量与「脚下」：两档天空由场景声明（见宿主 skyProfile），不在这条 shader 里判地图。
 *
 * uDeckLo/uDeckHi 是云层的覆盖率阈值：阈值越低，天空被云盖得越满。
 * 海上/暴风档要「压住远景」，阈值必须低；空岛档要「看见它悬在云上」，阈值一高，
 * 云就退成几片碎云，暖色天空才露得出来——否则整张图只剩一层灰。
 *
 * uLowerWarm 把地平线以下从「暗海」换成「被阳光照亮的云海」：空岛往下看是云，
 * 不是水，用暗色会在岛底压出一整块黑。
 */
uniform float uDeckLo, uDeckHi, uLowerWarm;
float skyToSun(vec3 d){ return clamp(dot(normalize(d.xz + vec2(1e-5)), normalize(uSunDir.xz)) * 0.5 + 0.5, 0.0, 1.0); }
vec3 horizonColor(vec3 d){
  float ts = skyToSun(d);
  vec3 c = mix(uHorAway, uHorAway * 1.25 + vec3(0.05, 0.03, 0.02), smoothstep(0.2, 0.75, ts));
  // 朝阳侧的暖带要收窄：ts 是半球的方位余弦，6 次方会把 90° 的扇面都染暖，
  // 低机位下整幅画面上半部就成了一片米黄（这是"整图发卡其"的老根）。
  c = mix(c, uHor * vec3(1.9, 1.55, 1.2), pow(ts, 24.0));
  c = mix(c, vec3(1.0, 0.60, 0.24) * 3.4, pow(ts, 34.0));
  return c;
}

void main() {
    vec3 d = normalize(vDir);
    float h = max(d.y, 0.0);
    float mu = dot(d, uSunDir);
    float s = max(mu, 0.0);
    float ts = skyToSun(d);

    // ---- clear sky behind / below the deck ----
    vec3 hc = horizonColor(d);
    // 地平线那条暖带之上的一档：取背离侧稍亮的同族色，不再另写一组常数——
    // 否则换档位（空岛白天 / 陆上黄昏）时这里会留在旧天色上。
    vec3 midC = mix(uHorAway * 1.18 + vec3(0.05, 0.045, 0.04), hc, pow(ts, 3.0));
    vec3 clearC = mix(hc, midC, smoothstep(0.0, 0.17, h));
    clearC = mix(clearC, uZen, smoothstep(0.10, 0.62, h));
    // aureole (mie glow round the sun)
    clearC += uSunCol * vec3(1.0, 0.86, 0.68) * (pow(s, 8.0) * 0.14 + pow(s, 64.0) * 0.55 + pow(s, 600.0) * 2.2 + pow(s, 6000.0) * 14.0);

    // ---- cloud deck ----
    vec2 cuv = d.xz / (h + 0.10) * vec2(0.62, 0.95);
    vec2 wind = vec2(-0.012, 0.004) * uTime;
    vec2 q = cuv + wind;
    float warp = fbm3(q * 0.45 + 7.1);
    vec2 qq = q + (warp - 0.5) * 1.3;
    float dens = fbm5(qq);
    float ridg = 1.0 - abs(2.0 * fbm3(qq * 3.1 + 5.0) - 1.0);
    dens = dens * 0.86 + (ridg - 0.6) * 0.16 * smoothstep(0.03, 0.25, h);
    float big = n2(q * 0.19 + 3.7);
    float body = dens * 0.74 + big * 0.36;
    float cov = smoothstep(uDeckLo, uDeckHi, body);
    float edge = mix(0.030, 0.285, pow(ts, 1.7));
    float rag = (n2(q * 0.9 + 11.0) - 0.5) * 0.16 + (dens - 0.5) * 0.10;
    float deck = smoothstep(edge - 0.035, edge + 0.11, h + rag * (0.35 + ts));
    cov *= deck;
    float hole = smoothstep(0.972, 0.9985, mu + (dens - 0.5) * 0.012);
    cov *= 1.0 - 0.93 * hole;
    float scud = smoothstep(0.55, 0.85, fbm3(q * vec2(0.55, 1.9) + 31.0)) * (1.0 - deck) * smoothstep(0.02, 0.10, h) * 0.55 * (1.0 - 0.8 * hole);

    // lighting: density gradient toward the sun = self shadowing of the underside relief
    vec2 sd = normalize(uSunDir.xz);
    float densS = fbm5(qq + sd * 0.22);
    float relief = clamp((dens - densS) * 4.5 + 0.5, 0.0, 1.0);
    float thick = smoothstep(0.40, 0.72, body);
    vec3 cool = mix(vec3(0.155, 0.195, 0.255), vec3(0.030, 0.042, 0.064), thick);
    cool *= 0.55 + 0.9 * relief * relief;
    cool += vec3(0.07, 0.10, 0.15) * pow(1.0 - thick, 3.0);
    float nearSun = pow(ts, 5.0) * exp(-max(h - edge, 0.0) * 4.5) * 0.9 + pow(s, 7.0) * 0.9;
    vec3 warm = (uHor * vec3(1.30, 0.66, 0.40)) * nearSun * (0.05 + 2.2 * relief * relief * relief) * 1.15;
    float rim = cov * (1.0 - cov) * 4.0;
    warm += uSunCol * rim * pow(ts, 4.0) * (0.5 + 1.6 * pow(s, 6.0)) * (1.0 - 0.85 * hole);
    vec3 cloudC = cool + warm;
    float fl = uFlash * pow(max(dot(d, uFlashDir), 0.0), 5.0);
    cloudC += vec3(0.55, 0.68, 1.0) * fl * (0.4 + 2.2 * dens * dens);
    cloudC = mix(cloudC, hc * 0.55 + cloudC * 0.45, exp(-h * 11.0));

    vec3 col = mix(clearC, cloudC, cov * 0.985);
    vec3 scudC = mix(vec3(0.10, 0.11, 0.14), uHor * 1.5, pow(ts, 3.0)) + uSunCol * pow(s, 24.0) * 2.0;
    col = mix(col, scudC, scud);

    float veil = (1.0 - cov * 0.92) * (1.0 - scud * 0.7);
    float disk = smoothstep(0.999905, 0.999955, mu);
    col += vec3(1.0, 0.80, 0.52) * disk * 110.0 * veil * (1.0 - uEnv);

    if (d.y < 0.0) {
        float t = clamp(-d.y * 5.0, 0.0, 1.0);
        vec3 low = mix(uHorAway * 0.42, vec3(0.060, 0.064, 0.070), uEnv);
        // 空岛往下看是**云海**，不是暗海：一层平色会被读成"贴了块卡其色的板"，
        // 所以给它低多边形大团的起伏（同一套 fbm，按视线斜率铺开，越远越挤），
        // 朝阳的一面提亮——远岛的轮廓要靠这层明暗才立得住。
        float sc = fbm3(d.xz / (abs(d.y) + 0.25) * 0.62 + vec2(3.1, 7.7));
        float sc2 = fbm3(d.xz / (abs(d.y) + 0.25) * 2.55 + vec2(11.3, 4.9));
        // 云海不是一张色纸：大团定明暗（受光面亮、沟谷冷），小团只负责破开平面。
        float puff = clamp(sc * 0.74 + sc2 * 0.40, 0.0, 1.0);
        // 亮面压到 0.80 而不是接近 1：这一层铺满整个画面下半部，一旦接近白，
        // 自动曝光会把它当成"主光"，整场跟着褪成一杯卡其色。
        // 色相偏暖（云海反照暖白）：它同时是崖壁下半部分的唯一环境光来源，
        // 灰白头会把这半张脸的阴影刷成冷蓝。
        vec3 seaC = mix(vec3(0.26, 0.31, 0.42), vec3(0.84, 0.80, 0.73), smoothstep(0.26, 0.74, puff));
        // 暖色只加在受光的那一撮团块上，加满整片会读成"沙地"。
        seaC += uHor * 0.05 * pow(ts, 3.0) * smoothstep(0.45, 0.85, puff);
        low = mix(low, seaC, uLowerWarm);
        low += uHor * 0.55 * pow(ts, 6.0) * exp(d.y * 7.0);
        col = mix(hc + uSunCol * pow(s, 48.0) * 1.5, low, smoothstep(0.0, 1.0, t));
    }
    col = mix(col, min(col, vec3(6.0)), uEnv);
    gl_FragColor = vec4(max(col, vec3(0.0)), 1.0);
}
`;

/** 256² xorshift 噪声图，天空云层使用。 */
function createNoiseTexture(): THREE.DataTexture {
  const size = 256;
  const data = new Uint8Array(size * size * 4);
  let t = 2654435769 >>> 0;
  const rand = (): number => {
    t ^= t << 13; t >>>= 0;
    t ^= t >>> 17;
    t ^= t << 5; t >>>= 0;
    return t / 4294967296;
  };
  for (let i = 0; i < size * size; i++) {
    data[i * 4] = rand() * 256;
    data[i * 4 + 1] = rand() * 256;
    data[i * 4 + 2] = rand() * 256;
    data[i * 4 + 3] = 255;
  }
  const tex = new THREE.DataTexture(data, size, size, THREE.RGBAFormat, THREE.UnsignedByteType);
  tex.wrapS = tex.wrapT = THREE.RepeatWrapping;
  // 最近邻会把 fbm 切成多边形色块，取 LinearFilter。
  tex.magFilter = tex.minFilter = THREE.LinearFilter;
  tex.generateMipmaps = false;
  tex.colorSpace = THREE.NoColorSpace;
  tex.needsUpdate = true;
  return tex;
}

/**
 * 程序化天空穹顶部件。
 *
 * 球面天空：顶点的 position 直接当视线方向，normalize 后是连续的球面方向场。
 * 原来是 BoxGeometry，六个面各自线性插值，方向场在面边界断开，云层在地平线上被切成
 * 一块块直角亮板（远景里那些"半透明纸片楼"）。
 */
export class SkyDomeRig {
  readonly mesh: THREE.Mesh;
  readonly mat: THREE.ShaderMaterial;
  private readonly scene: THREE.Scene;
  private readonly renderer: THREE.WebGLRenderer;
  private readonly geo: THREE.BufferGeometry;
  private readonly noise: THREE.DataTexture;
  /** 已烘进环境贴图的天空档位：同一档不重复烘。 */
  private envKey = '';
  /** 本部件自己烘焙 / 兜底的环境贴图（只释放自己持有的那张，不误释放场景里别家的 IBL）。 */
  private bakedEnvironment: THREE.Texture | null = null;

  constructor(scene: THREE.Scene, renderer: THREE.WebGLRenderer, options: SkyDomeRigOptions) {
    this.scene = scene;
    this.renderer = renderer;
    this.noise = createNoiseTexture();
    this.geo = new THREE.SphereGeometry(1, 48, 24);
    this.mat = new THREE.ShaderMaterial({
      name: 'saltline-sky',
      vertexShader: SKY_VERT,
      fragmentShader: SKY_FRAG,
      side: THREE.BackSide,
      depthWrite: false,
      depthTest: true,
      fog: false,
      toneMapped: false,
      uniforms: {
        tNoise: { value: this.noise },
        uTime: { value: 0 },
        uEnv: { value: 0 },
        uFlash: { value: 0 },
        uFlashDir: { value: new THREE.Vector3(-0.5, 0.5, -0.7).normalize() },
        uSunDir: { value: options.sunDir.clone() },
        uZen: { value: new THREE.Color(...options.profile.zenith) },
        uHor: { value: new THREE.Color(...options.profile.horizon) },
        uHorAway: { value: new THREE.Color(...options.profile.horizonAway) },
        uSunCol: { value: options.sunColor.clone() },
        uDeckLo: { value: options.profile.deckLo },
        uDeckHi: { value: options.profile.deckHi },
        uLowerWarm: { value: options.profile.lowerWarm },
      },
    });
    this.mesh = new THREE.Mesh(this.geo, this.mat);
    this.mesh.name = 'sky';
    this.mesh.frustumCulled = false;
    this.mesh.renderOrder = -1000;
    this.mesh.castShadow = false;
    this.mesh.receiveShadow = false;
    this.mesh.matrixAutoUpdate = false;
    scene.add(this.mesh);

    this.applyProfile(options.profile);
    if (options.bakeEnvironment) this.bakeEnvironment(options.profile);
  }

  /**
   * 应用天空档位；返回档位是否相对上次发生变化（供宿主判断是否需要重烘环境贴图）。
   * 仅写天空可见性 uniforms；体积光 / 太阳强度由宿主后处理与太阳 rig 读取本档额外字段。
   */
  applyProfile(profile: SkyProfile): boolean {
    const u = this.mat.uniforms;
    u.uDeckLo.value = profile.deckLo;
    u.uDeckHi.value = profile.deckHi;
    u.uLowerWarm.value = profile.lowerWarm;
    (u.uZen.value as THREE.Color).setRGB(profile.zenith[0], profile.zenith[1], profile.zenith[2]);
    (u.uHor.value as THREE.Color).setRGB(profile.horizon[0], profile.horizon[1], profile.horizon[2]);
    (u.uHorAway.value as THREE.Color).setRGB(
      profile.horizonAway[0],
      profile.horizonAway[1],
      profile.horizonAway[2],
    );
    const key = JSON.stringify(profile);
    const changed = key !== this.envKey;
    this.envKey = key;
    return changed;
  }

  /**
   * 运行期同步太阳方向与颜色（太阳方位 / 高度角变化时由宿主调用）。
   * 只改 uniform，不触发重烘；需要重烘环境贴图时由宿主在节流窗口后调用 `bakeEnvironment`。
   */
  setSun(sunDir: THREE.Vector3, sunColor?: THREE.Color | number): void {
    const u = this.mat.uniforms;
    if (sunDir.lengthSq() > 1e-12) {
      (u.uSunDir.value as THREE.Vector3).copy(sunDir).normalize();
    }
    if (sunColor !== undefined) {
      if (typeof sunColor === 'number') (u.uSunCol.value as THREE.Color).set(sunColor);
      else (u.uSunCol.value as THREE.Color).copy(sunColor);
    }
  }

  /** 当前天空太阳方向（副本；诊断 / 重烘键用）。 */
  get sunDir(): THREE.Vector3 {
    return (this.mat.uniforms.uSunDir.value as THREE.Vector3).clone();
  }

  /** 一次性把当前天空以 uEnv=1 捕获成环境贴图（PMREM）。 */
  bakeEnvironment(profile: SkyProfile): void {
    const pmrem = new THREE.PMREMGenerator(this.renderer);
    const envMat = this.mat.clone();
    envMat.uniforms.uEnv = { value: 1 };
    // 环境贴图必须按**当前档位**烘：默认那档是黄昏暖橙，拿它当空岛白天的高空天光，
    // 整场会走成一杯卡其色（环境光 2.0 倍乘在暖橙上，比太阳还强）。
    envMat.uniforms.uZen.value.setRGB(profile.zenith[0], profile.zenith[1], profile.zenith[2]);
    envMat.uniforms.uHor.value.setRGB(profile.horizon[0], profile.horizon[1], profile.horizon[2]);
    envMat.uniforms.uHorAway.value.setRGB(profile.horizonAway[0], profile.horizonAway[1], profile.horizonAway[2]);
    envMat.uniforms.uDeckLo.value = profile.deckLo;
    envMat.uniforms.uDeckHi.value = profile.deckHi;
    envMat.uniforms.uLowerWarm.value = profile.lowerWarm;
    const envScene = new THREE.Scene();
    const envMesh = new THREE.Mesh(this.geo, envMat);
    envMesh.frustumCulled = false;
    envScene.add(envMesh);
    try {
      const env = pmrem.fromScene(envScene, 0, 0.1, 100);
      this.bakedEnvironment?.dispose();
      this.bakedEnvironment = env.texture;
      this.scene.environment = env.texture;
      this.scene.environmentIntensity = profile.envIntensity;
    } catch (err) {
      // PMREM 捕获失败：按天空档位基色退纯色 CubeTexture，避免场景无环境反射。
      console.error('[render] sky environment capture failed, fallback to CubeTexture', err);
      this.bakedEnvironment?.dispose();
      const fallback = createFallbackEnvironment(
        new THREE.Color(...profile.horizon),
        new THREE.Color(...profile.zenith),
      );
      this.bakedEnvironment = fallback;
      this.scene.environment = fallback;
      this.scene.environmentIntensity = profile.envIntensity;
    } finally {
      envMat.dispose();
      pmrem.dispose();
    }
  }

  /** 推进天空时间uniform（云向风漂移）。 */
  update(time: number): void {
    this.mat.uniforms.uTime.value = time;
  }

  /** 本部件烘焙的环境贴图当前是否挂在场景上（切到别的 IBL 来源后宿主可据此回切）。 */
  get environment(): THREE.Texture | null {
    return this.bakedEnvironment;
  }

  /** 释放网格 / 材质 / 噪声贴图并把穹顶从场景摘除；自烘环境贴图一并释放。 */
  dispose(): void {
    if (this.scene.environment === this.bakedEnvironment) this.scene.environment = null;
    this.bakedEnvironment?.dispose();
    this.bakedEnvironment = null;
    this.scene.remove(this.mesh);
    this.mat.dispose();
    this.geo.dispose();
    this.noise.dispose();
  }
}
