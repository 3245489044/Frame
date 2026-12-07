export const DOWN_FRAG = /* glsl */ `
uniform sampler2D tSrc;
uniform vec2 uTexel;
uniform float uFirst;
varying vec2 vUv;
void main() {
  vec3 c = texture2D(tSrc, vUv).rgb * 4.0;
  c += texture2D(tSrc, vUv + uTexel * vec2(-1.0, -1.0)).rgb;
  c += texture2D(tSrc, vUv + uTexel * vec2(1.0, -1.0)).rgb;
  c += texture2D(tSrc, vUv + uTexel * vec2(-1.0, 1.0)).rgb;
  c += texture2D(tSrc, vUv + uTexel * vec2(1.0, 1.0)).rgb;
  c /= 8.0;
  if (uFirst > 0.5) c = min(c, vec3(14.0));
  gl_FragColor = vec4(c, 1.0);
}
`;

export const UP_FRAG = /* glsl */ `
uniform sampler2D tLow;
uniform sampler2D tHigh;
uniform vec2 uTexel;
uniform float uMix;
varying vec2 vUv;
void main() {
  vec3 s = texture2D(tLow, vUv).rgb * 4.0;
  s += texture2D(tLow, vUv + vec2(uTexel.x, 0.0)).rgb * 2.0;
  s += texture2D(tLow, vUv - vec2(uTexel.x, 0.0)).rgb * 2.0;
  s += texture2D(tLow, vUv + vec2(0.0, uTexel.y)).rgb * 2.0;
  s += texture2D(tLow, vUv - vec2(0.0, uTexel.y)).rgb * 2.0;
  s += texture2D(tLow, vUv + uTexel).rgb;
  s += texture2D(tLow, vUv - uTexel).rgb;
  s += texture2D(tLow, vUv + vec2(uTexel.x, -uTexel.y)).rgb;
  s += texture2D(tLow, vUv + vec2(-uTexel.x, uTexel.y)).rgb;
  s /= 16.0;
  vec3 h = texture2D(tHigh, vUv).rgb;
  gl_FragColor = vec4(mix(h, s, uMix), 1.0);
}
`;

export const STREAK_FRAG = /* glsl */ `
uniform sampler2D tSrc;
uniform vec2 uTexel;
uniform float uThreshold;
varying vec2 vUv;
void main() {
  vec3 s = vec3(0.0);
  for (int i = -4; i <= 4; i++) {
    s += texture2D(tSrc, vUv + vec2(float(i) * uTexel.x, 0.0)).rgb;
  }
  s /= 9.0;
  s = max(s - uThreshold, 0.0);
  gl_FragColor = vec4(s, 1.0);
}
`;
