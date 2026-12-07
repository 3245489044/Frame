import { DEPTH_COMMON } from './common.js';

export const VOL_FRAG = /* glsl */ `
#include <packing>
${DEPTH_COMMON}
uniform sampler2D tDepth;
uniform sampler2D tShadow;
uniform mat4 uInvProj;
uniform mat4 uInvView;
uniform mat4 uShadowMatrix;
uniform vec3 uCamPos;
uniform vec3 uSunDir;
uniform vec3 uSunColor;
uniform vec3 uAmbient;
uniform vec3 uHor;
uniform vec3 uHorAway;
uniform vec2 uRes;
uniform float uNear, uFar, uSigma, uMaxDist, uStrength, uHasShadow;
uniform float uFarZ, uFarHaze;
varying vec2 vUv;

vec3 volHorizon(vec3 d) {
  float ts = clamp(dot(normalize(d.xz + vec2(1e-5)), normalize(uSunDir.xz)) * 0.5 + 0.5, 0.0, 1.0);
  vec3 c = mix(uHorAway, uHorAway * 1.25 + vec3(0.05, 0.03, 0.02), smoothstep(0.2, 0.75, ts));
  c = mix(c, uHor * vec3(1.9, 1.55, 1.2), pow(ts, 6.0));
  c = mix(c, vec3(1.0, 0.60, 0.24) * 3.4, pow(ts, 34.0));
  return c;
}

float shadowAt(vec3 wp) {
  if (uHasShadow < 0.5) return 1.0;
  vec4 sp = uShadowMatrix * vec4(wp, 1.0);
  vec3 sc = sp.xyz / sp.w;
  if (sc.x < 0.0 || sc.x > 1.0 || sc.y < 0.0 || sc.y > 1.0 || sc.z > 1.0) return 1.0;
  float sd = unpackRGBAToDepth(texture2D(tShadow, sc.xy));
  return step(sc.z, sd + 0.0015);
}

void main() {
  float d = slLinDepth(texture2D(tDepth, vUv).r, uNear, uFar);
  vec3 vp = slViewPos(vUv, d, uInvProj);
  vec3 wp = (uInvView * vec4(vp, 1.0)).xyz;
  vec3 rd = normalize(wp - uCamPos);
  float raw = distance(wp, uCamPos);
  // 参考：天空也参与散射，但只积分到 0.55 * maxDist
  bool isSky = d > uFarZ * 0.97;
  float maxT = min(raw, isSky ? uMaxDist * 0.55 : uMaxDist);
  float stepLen = maxT / 16.0;
  float jitter = fract(sin(dot(vUv, vec2(12.9898, 78.233))) * 43758.5453);
  float acc = 0.0;
  for (int i = 0; i < 16; i++) {
    float t = (float(i) + jitter) * stepLen;
    acc += shadowAt(uCamPos + rd * t);
  }
  acc /= 16.0;
  float phase = 0.25 + 0.75 * pow(max(dot(rd, uSunDir), 0.0), 6.0);
  float fogAmt = 1.0 - exp(-uSigma * maxT);
  vec3 col = uSunColor * acc * phase * fogAmt * uStrength + uAmbient * fogAmt * 0.12;
  // 远场解析雾：远景融进当前方向的 horizonColor（参考 volFarHaze .42）
  if (!isSky && raw > uMaxDist) {
    float tau = uSigma * uFarHaze * (raw - uMaxDist);
    float Tf = exp(-tau);
    vec3 hc = volHorizon(rd) * 0.50 + uAmbient * 0.6;
    col += hc * (1.0 - Tf);
  }
  gl_FragColor = vec4(col, 1.0);
}
`;
