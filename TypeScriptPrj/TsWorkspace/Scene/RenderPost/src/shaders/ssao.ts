import { DEPTH_COMMON } from './common.js';

export const SSAO_FRAG = /* glsl */ `
${DEPTH_COMMON}
uniform sampler2D tDepth;
uniform mat4 uInvProj;
uniform mat4 uProj;
uniform vec2 uRes;
uniform float uNear, uFar, uRadius, uIntensity;
varying vec2 vUv;

float hash(vec2 p) {
  p = fract(p * vec2(123.34, 456.21));
  p += dot(p, p + 45.32);
  return fract(p.x * p.y);
}

void main() {
  vec2 texel = 1.0 / uRes;
  float d = slLinDepth(texture2D(tDepth, vUv).r, uNear, uFar);
  if (d > uFar * 0.92) { gl_FragColor = vec4(1.0); return; }
  vec3 p = slViewPos(vUv, d, uInvProj);
  vec3 px = slViewPos(vUv + vec2(texel.x, 0.0), slLinDepth(texture2D(tDepth, vUv + vec2(texel.x, 0.0)).r, uNear, uFar), uInvProj);
  vec3 py = slViewPos(vUv + vec2(0.0, texel.y), slLinDepth(texture2D(tDepth, vUv + vec2(0.0, texel.y)).r, uNear, uFar), uInvProj);
  vec3 n = normalize(cross(px - p, py - p));
  if (dot(n, -p) < 0.0) n = -n;

  vec3 t = normalize(vec3(n.y, -n.x, 0.0) + vec3(1e-4));
  vec3 b = cross(n, t);
  float rot = hash(vUv * 1733.0) * 6.2831853;
  float occ = 0.0;
  for (int i = 0; i < 12; i++) {
    float fi = float(i);
    float a = fract(sin(fi * 12.9898 + rot) * 43758.5453) * 6.2831853;
    float r = sqrt(fract(sin(fi * 78.233 + rot) * 43758.5453));
    vec3 dir = t * cos(a) * r + b * sin(a) * r + n * sqrt(max(0.0, 1.0 - r * r));
    vec3 sp = p + dir * uRadius;
    vec4 clip = uProj * vec4(sp, 1.0);
    clip.xyz /= clip.w;
    vec2 suv = clip.xy * 0.5 + 0.5;
    if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) continue;
    float sd = slLinDepth(texture2D(tDepth, suv).r, uNear, uFar);
    vec3 spos = slViewPos(suv, sd, uInvProj);
    float range = smoothstep(0.0, 1.0, uRadius / max(0.001, abs(p.z - spos.z)));
    occ += (spos.z >= sp.z + 0.015 ? 1.0 : 0.0) * range;
  }
  float ao = 1.0 - (occ / 12.0) * uIntensity;
  gl_FragColor = vec4(vec3(clamp(ao, 0.0, 1.0)), 1.0);
}
`;
