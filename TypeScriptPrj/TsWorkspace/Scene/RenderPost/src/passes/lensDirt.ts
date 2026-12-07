import * as THREE from 'three';

/** 512×288 镜头脏污贴图（参考 lens dirt，灰尘 + 指纹 + 擦拭痕）。 */
export function createLensDirt(): THREE.CanvasTexture {
  const w = 512;
  const h = 288;
  const canvas = document.createElement('canvas');
  canvas.width = w;
  canvas.height = h;
  const ctx = canvas.getContext('2d');
  if (ctx) {
    ctx.fillStyle = '#000';
    ctx.fillRect(0, 0, w, h);
    let seed = 99173;
    const rnd = (): number => {
      seed = (seed * 16807) % 2147483647;
      return seed / 2147483647;
    };
    // 大块污渍
    for (let i = 0; i < 26; i++) {
      const x = rnd() * w;
      const y = rnd() * h;
      const r = 16 + rnd() * 90;
      const g = ctx.createRadialGradient(x, y, 0, x, y, r);
      const a = 0.05 + rnd() * 0.18;
      g.addColorStop(0, `rgba(255,255,255,${a})`);
      g.addColorStop(1, 'rgba(255,255,255,0)');
      ctx.fillStyle = g;
      ctx.fillRect(x - r, y - r, r * 2, r * 2);
    }
    // 擦拭划痕
    ctx.lineCap = 'round';
    for (let i = 0; i < 40; i++) {
      ctx.strokeStyle = `rgba(255,255,255,${0.03 + rnd() * 0.09})`;
      ctx.lineWidth = 0.6 + rnd() * 2.4;
      ctx.beginPath();
      const x = rnd() * w;
      const y = rnd() * h;
      ctx.moveTo(x, y);
      ctx.quadraticCurveTo(x + (rnd() - 0.5) * 120, y + (rnd() - 0.5) * 60, x + (rnd() - 0.5) * 200, y + (rnd() - 0.5) * 90);
      ctx.stroke();
    }
    // 细小灰尘
    for (let i = 0; i < 2200; i++) {
      ctx.fillStyle = `rgba(255,255,255,${0.04 + rnd() * 0.16})`;
      ctx.fillRect(rnd() * w, rnd() * h, 1 + rnd() * 2, 1 + rnd() * 2);
    }
  }
  const tex = new THREE.CanvasTexture(canvas);
  tex.colorSpace = THREE.NoColorSpace;
  tex.wrapS = tex.wrapT = THREE.ClampToEdgeWrapping;
  tex.needsUpdate = true;
  return tex;
}
