export const FINAL_FRAG = /* glsl */ `
uniform sampler2D tSrc;
uniform vec2 uTexel;
uniform float uTime, uGrain, uSharpen;
varying vec2 vUv;

vec3 toSRGB(vec3 c) {
  return mix(c * 12.92, 1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
}
float luma(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }
float hash(vec2 p) {
  p = fract(p * vec2(123.34, 456.21));
  p += dot(p, p + 45.32);
  return fract(p.x * p.y);
}

void main() {
  vec3 c = toSRGB(texture2D(tSrc, vUv).rgb);

  // 轻量 FXAA：按亮度对比沿方向混合
  vec3 nw = toSRGB(texture2D(tSrc, vUv + vec2(-uTexel.x, -uTexel.y)).rgb);
  vec3 ne = toSRGB(texture2D(tSrc, vUv + vec2(uTexel.x, -uTexel.y)).rgb);
  vec3 sw = toSRGB(texture2D(tSrc, vUv + vec2(-uTexel.x, uTexel.y)).rgb);
  vec3 se = toSRGB(texture2D(tSrc, vUv + vec2(uTexel.x, uTexel.y)).rgb);
  float lc = luma(c);
  float lmin = min(lc, min(min(luma(nw), luma(ne)), min(luma(sw), luma(se))));
  float lmax = max(lc, max(max(luma(nw), luma(ne)), max(luma(sw), luma(se))));
  if (lmax - lmin > max(0.0312, lmax * 0.10)) {
    vec2 dir = vec2(-((luma(nw) + luma(ne)) - (luma(sw) + luma(se))), (luma(nw) + luma(sw)) - (luma(ne) + luma(se)));
    float rcp = 1.0 / (min(abs(dir.x), abs(dir.y)) + 0.0078125);
    dir = clamp(dir * rcp, vec2(-8.0), vec2(8.0)) * uTexel;
    vec3 a = 0.5 * (toSRGB(texture2D(tSrc, vUv + dir * (1.0 / 3.0 - 0.5)).rgb) + toSRGB(texture2D(tSrc, vUv + dir * (2.0 / 3.0 - 0.5)).rgb));
    vec3 b = a * 0.5 + 0.25 * (toSRGB(texture2D(tSrc, vUv - dir * 0.5).rgb) + toSRGB(texture2D(tSrc, vUv + dir * 0.5).rgb));
    c = (luma(b) < lmin || luma(b) > lmax) ? a : b;
  }

  // 反锐化
  vec3 blur = (nw + ne + sw + se) * 0.25;
  c += (c - blur) * uSharpen;

  // 亮度加权胶片颗粒 + dither
  vec2 seed = gl_FragCoord.xy + fract(uTime * vec2(7.31, 3.17)) * vec2(311.7, 173.3);
  float g = hash(seed) + hash(seed + 57.3) - 1.0;
  float l = luma(c);
  c += g * uGrain * mix(1.0, 0.30, smoothstep(0.25, 0.9, l)) * (0.35 + 0.65 * smoothstep(0.0, 0.08, l));
  c += (hash(gl_FragCoord.xy * 1.37 + 11.0) + hash(gl_FragCoord.xy * 0.71 + 3.0) - 1.0) / 255.0;

  gl_FragColor = vec4(clamp(c, 0.0, 1.0), 1.0);
}
`;
