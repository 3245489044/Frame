import { DEPTH_COMMON } from './common.js';

export const BLUR_FRAG = /* glsl */ `
${DEPTH_COMMON}
uniform sampler2D tSrc;
uniform sampler2D tDepth;
uniform vec2 uTexel;
uniform float uNear, uFar, uTol;
varying vec2 vUv;
void main() {
  float dc = slLinDepth(texture2D(tDepth, vUv).r, uNear, uFar);
  vec3 sum = texture2D(tSrc, vUv).rgb;
  float w = 1.0;
  for (int i = 1; i <= 4; i++) {
    float fi = float(i);
    vec2 o = uTexel * fi * 1.35;
    vec2 uvA = vUv + o;
    vec2 uvB = vUv - o;
    float dA = slLinDepth(texture2D(tDepth, uvA).r, uNear, uFar);
    float dB = slLinDepth(texture2D(tDepth, uvB).r, uNear, uFar);
    float wA = 1.0 / (1.0 + abs(dA - dc) / uTol);
    float wB = 1.0 / (1.0 + abs(dB - dc) / uTol);
    sum += texture2D(tSrc, uvA).rgb * wA + texture2D(tSrc, uvB).rgb * wB;
    w += wA + wB;
  }
  gl_FragColor = vec4(sum / w, 1.0);
}
`;
