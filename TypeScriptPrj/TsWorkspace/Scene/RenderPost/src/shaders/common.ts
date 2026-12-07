export const QUAD_VERT = /* glsl */ `
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = vec4(position, 1.0);
}
`;

export const DEPTH_COMMON = /* glsl */ `
float slLinDepth(float d, float n, float f) {
  float z = d * 2.0 - 1.0;
  return (2.0 * n * f) / (f + n - z * (f - n));
}
vec3 slViewPos(vec2 uv, float d, mat4 invProj) {
  vec2 ndc = uv * 2.0 - 1.0;
  vec4 p = invProj * vec4(ndc, 1.0, 1.0);
  p.xyz /= p.w;
  return p.xyz * (d / max(1e-4, -p.z));
}
`;
