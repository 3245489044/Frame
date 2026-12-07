/** 太阳可见度通道：沿太阳方向对阴影贴图做短距离步进，输出 0..1。 */
export const SUNVIS_FRAG = /* glsl */ `
#include <packing>
uniform sampler2D tShadow;
uniform mat4 uShadowMatrix;
uniform vec3 uCamPos;
uniform vec3 uSunDir;
uniform float uHasShadow;
varying vec2 vUv;
void main() {
  float vis = 1.0;
  if (uHasShadow > 0.5) {
    float acc = 0.0;
    for (int i = 0; i < 12; i++) {
      vec3 wp = uCamPos + uSunDir * (3.0 + float(i) * 7.0);
      vec4 sp = uShadowMatrix * vec4(wp, 1.0);
      vec3 sc = sp.xyz / sp.w;
      if (sc.x < 0.0 || sc.x > 1.0 || sc.y < 0.0 || sc.y > 1.0 || sc.z > 1.0) {
        acc += 1.0;
        continue;
      }
      float sd = unpackRGBAToDepth(texture2D(tShadow, sc.xy));
      acc += step(sc.z - 0.0025, sd);
    }
    vis = acc / 12.0;
  }
  gl_FragColor = vec4(vec3(vis), 1.0);
}
`;
