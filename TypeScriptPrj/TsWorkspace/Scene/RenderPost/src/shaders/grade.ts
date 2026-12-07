export const GRADE_FRAG = /* glsl */ `
uniform sampler2D tScene;
uniform sampler2D tBloom;
uniform sampler2D tStreak;
uniform sampler2D tAdapt;
uniform sampler2D tDirt;
uniform sampler2D tSunVis;
uniform float uTime, uAspect, uBloom, uStreak, uCA, uVignette;
uniform float uDamage, uLowHealth, uAds, uSaturation, uExposure;
uniform float uKey, uMinE, uMaxE, uAuto, uAgxMix;
uniform vec2 uSunScreen;
uniform vec3 uSunColor;
uniform float uSunVis, uDirt, uFlare, uLookPower, uLookSat;
uniform vec2 uMotion;
varying vec2 vUv;

/** 相机运动模糊：沿上一帧到当前帧的屏幕位移做单向 5 tap 拖尾。
 *  位移为 0 时五档采样落在同一像素、权重和为 1，等价于原图，无需分支。 */
vec3 slSceneSample(vec2 uv) {
  vec2 mo = uMotion * step(0.0005, length(uMotion));
  vec3 acc = texture2D(tScene, uv).rgb * 0.34;
  acc += texture2D(tScene, uv - mo * 0.25).rgb * 0.26;
  acc += texture2D(tScene, uv - mo * 0.5).rgb * 0.2;
  acc += texture2D(tScene, uv - mo * 0.75).rgb * 0.12;
  acc += texture2D(tScene, uv - mo).rgb * 0.08;
  return acc;
}

float slHash(vec2 p) {
  p = fract(p * vec2(123.34, 456.21));
  p += dot(p, p + 45.32);
  return fract(p.x * p.y);
}
float slNoise(vec2 p) {
  vec2 i = floor(p);
  vec2 f = fract(p);
  vec2 u = f * f * (3.0 - 2.0 * f);
  return mix(mix(slHash(i), slHash(i + vec2(1.0, 0.0)), u.x), mix(slHash(i + vec2(0.0, 1.0)), slHash(i + vec2(1.0, 1.0)), u.x), u.y);
}
float luma(vec3 c) { return dot(c, vec3(0.2126, 0.7152, 0.0722)); }

// ---- AgX (Filament/Blender fit, as in three.js) ----
const mat3 SL_REC2020_TO_SRGB = mat3(vec3(1.6605, -0.1246, -0.0182), vec3(-0.5876, 1.1329, -0.1006), vec3(-0.0728, -0.0083, 1.1187));
const mat3 SL_SRGB_TO_REC2020 = mat3(vec3(0.6274, 0.0691, 0.0164), vec3(0.3293, 0.9195, 0.0880), vec3(0.0433, 0.0113, 0.8956));
vec3 slAgxContrast(vec3 x) {
  vec3 x2 = x * x;
  vec3 x4 = x2 * x2;
  return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
}
vec3 slAgx(vec3 color) {
  const mat3 inset = mat3(vec3(0.856627153315983, 0.137318972929847, 0.11189821299995), vec3(0.0951212405381588, 0.761241990602591, 0.0767994186031903), vec3(0.0482516061458583, 0.101439036467562, 0.811302368396859));
  const mat3 outset = mat3(vec3(1.1271005818144368, -0.1413297634984383, -0.14132976349843826), vec3(-0.11060664309660323, 1.157823702216272, -0.11060664309660294), vec3(-0.016493938717834573, -0.016493938717834257, 1.2519364065950405));
  const float minEv = -12.47393, maxEv = 4.026069;
  color = inset * (SL_SRGB_TO_REC2020 * color);
  color = clamp((log2(max(color, 1e-10)) - minEv) / (maxEv - minEv), 0.0, 1.0);
  color = slAgxContrast(color);
  float l = dot(color, vec3(0.2126, 0.7152, 0.0722));
  color = pow(max(color, vec3(0.0)), vec3(uLookPower));
  color = l + (color - l) * uLookSat;
  color = outset * color;
  color = pow(max(color, vec3(0.0)), vec3(2.2));
  return clamp(SL_REC2020_TO_SRGB * color, 0.0, 1.0);
}
vec3 slAces(vec3 c) {
  const mat3 inM = mat3(vec3(0.59719, 0.07600, 0.02840), vec3(0.35458, 0.90834, 0.13383), vec3(0.04823, 0.01566, 0.83777));
  const mat3 outM = mat3(vec3(1.60475, -0.10208, -0.00327), vec3(-0.53108, 1.10813, -0.07276), vec3(-0.07367, -0.00605, 1.07602));
  vec3 v = inM * (c * 1.3);
  vec3 a = v * (v + 0.0245786) - 0.000090537;
  vec3 b = v * (0.983729 * v + 0.4329510) + 0.238081;
  return clamp(outM * (a / b), 0.0, 1.0);
}
float slExposure() {
  float a = texture2D(tAdapt, vec2(0.5)).r;
  return uExposure * mix(1.0, clamp(pow(uKey / max(a, 1e-4), 0.85), uMinE, uMaxE), uAuto);
}

void main() {
  vec2 c = vUv - 0.5;
  vec2 asp = vec2(uAspect, 1.0);
  float r2 = dot(c * asp, c * asp) / (0.25 * (uAspect * uAspect + 1.0));

  vec2 off = c * r2 * (uCA + uDamage * 0.003);
  vec3 mid = slSceneSample(vUv);
  vec3 col = vec3(
    slSceneSample(vUv + off).r,
    mid.g,
    slSceneSample(vUv - off).b
  );

  vec3 bloom = texture2D(tBloom, vUv).rgb;
  col = mix(col, bloom, uBloom);
  col += texture2D(tStreak, vUv).rgb * vec3(0.45, 0.62, 1.0) * uStreak;

  // 镜头脏污 + 太阳眩光/鬼影（对齐原版 lens dirt / flare）
  vec2 dsun = vUv - uSunScreen;
  dsun.x *= uAspect;
  float dsunD = length(dsun);
  float sunVis = uSunVis * mix(0.06, 1.0, texture2D(tSunVis, vec2(0.5)).r);
  float halo = pow(max(0.0, 1.0 - dsunD * 1.15), 4.0);
  float glow = pow(max(0.0, 1.0 - dsunD * 2.6), 8.0);
  float dirtN = texture2D(tDirt, vUv * vec2(1.0, uAspect)).r;
  float dirtMask = smoothstep(0.30, 0.82, dirtN);
  col += uSunColor * sunVis * (halo * 0.32 + glow * 0.50 + halo * dirtMask * uDirt * 9.0) * uFlare;
  // 鬼影链：沿「太阳 → 画面中心」方向镜像排列的微弱色盘
  vec2 axis = vec2(0.5) - uSunScreen;
  for (int i = 0; i < 5; i++) {
    float fi = float(i);
    vec2 guv = uSunScreen + axis * (0.55 + fi * 0.62);
    if (guv.x < 0.0 || guv.x > 1.0 || guv.y < 0.0 || guv.y > 1.0) continue;
    vec3 gcol = texture2D(tScene, guv).rgb;
    float gr = length((guv - 0.5) * vec2(uAspect, 1.0));
    float ring = smoothstep(0.014, 0.0, abs(gr - (0.055 + fi * 0.030)));
    float gk = (0.024 + 0.020 * fi) * (1.0 - fi * 0.15);
    col += gcol * vec3(1.0, 0.74, 0.46) * ring * gk * sunVis;
  }

  // exposure: manual * eye adaptation（参考 slExposure）
  col *= slExposure();
  // filmic curve: ACES 负责暖橙和力度，AgX 负责高光滚到白
  col = mix(slAces(col), slAgx(col), uAgxMix);

  float l = dot(col, vec3(0.2126, 0.7152, 0.0722));
  vec3 sh = vec3(0.80, 1.01, 1.13);
  vec3 hi = vec3(1.07, 1.0, 0.90);
  col *= mix(sh, hi, smoothstep(0.03, 0.55, l));
  col = mix(col, col * col * (3.0 - 2.0 * col), 0.22);
  col = col * 0.988 + vec3(0.006, 0.0085, 0.011);

  float sat = uSaturation * (1.0 - 0.65 * uLowHealth) * (1.0 - 0.5 * uDamage);
  l = dot(col, vec3(0.2126, 0.7152, 0.0722));
  col = mix(vec3(l), col, sat);

  float vig = uVignette + uLowHealth * 0.55 + uAds * 0.22;
  float vr = smoothstep(0.15 - uAds * 0.08, 1.05, r2);
  col *= 1.0 - vig * vr * vr * (3.0 - 2.0 * vr);

  float edge = smoothstep(0.35, 1.05, r2);
  col = mix(col, vec3(0.55, 0.02, 0.01) * (0.35 + l), clamp(uDamage * edge * 0.5, 0.0, 1.0));

  gl_FragColor = vec4(max(col, vec3(0.0)), 1.0);
}
`;
