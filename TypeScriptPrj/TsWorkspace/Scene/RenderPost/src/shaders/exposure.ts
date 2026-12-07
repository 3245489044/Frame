export const ADAPT_FRAG = /* glsl */ `
uniform sampler2D tPrev;
uniform sampler2D tLum;
uniform sampler2D tSunVis;
uniform float uRate;
varying vec2 vUv;
void main() {
  vec3 c = texture2D(tLum, vec2(0.5)).rgb;
  c += texture2D(tLum, vec2(0.25, 0.5)).rgb;
  c += texture2D(tLum, vec2(0.75, 0.5)).rgb;
  c += texture2D(tLum, vec2(0.5, 0.25)).rgb;
  c += texture2D(tLum, vec2(0.5, 0.75)).rgb;
  float lum = dot(c / 5.0, vec3(0.2126, 0.7152, 0.0722));
  // 参考 Q9：太阳可见时压低测光值，避免逆光画面被太阳拉暗。
  lum *= mix(1.0, 0.72, clamp(texture2D(tSunVis, vec2(0.5)).r, 0.0, 1.0));
  float prev = texture2D(tPrev, vec2(0.5)).r;
  if (prev < 1e-4) prev = lum;
  gl_FragColor = vec4(mix(prev, lum, uRate), 0.0, 0.0, 1.0);
}
`;
