export const COMPOSITE_FRAG = /* glsl */ `
uniform sampler2D tColor;
uniform sampler2D tAO;
uniform sampler2D tVol;
uniform float uAoOn, uVolOn, uAoStrength;
varying vec2 vUv;
void main() {
  vec3 c = texture2D(tColor, vUv).rgb;
  float ao = mix(1.0, texture2D(tAO, vUv).r, uAoOn);
  ao = mix(1.0, ao, uAoStrength);
  vec3 vol = texture2D(tVol, vUv).rgb * uVolOn;
  gl_FragColor = vec4(c * ao + vol, 1.0);
}
`;
