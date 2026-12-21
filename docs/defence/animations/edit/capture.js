// Sharp, smooth screen capture: Chrome's own screencast (every painted frame, JPEG) instead of Playwright's video,
// at 2x pixels, then ffmpeg makes a constant 30 fps MP4 and can crop a part of the page to fill the frame.
const fs = require('fs'), path = require('path');
const { execFileSync } = require('child_process');

// chromium.launch(C.LAUNCH): 2x pixels (else the screencast sends 1080 px frames) and the Mac's GPU (Metal). Without the
// GPU, headless Chromium draws WebGL on the CPU (SwiftShader): the 3D board ran at 21 fps and the capture got 17; with it
// 55 and 60 (measured 21/12).
const LAUNCH = { args: ['--force-device-scale-factor=2', '--enable-gpu', '--use-angle=metal', '--ignore-gpu-blocklist'] };

async function startCapture(page, dir) {
  fs.rmSync(dir, { recursive: true, force: true }); fs.mkdirSync(dir, { recursive: true });
  const cdp = await page.context().newCDPSession(page), frames = [];
  const cap = { frames, gap: 0 };   // gap: least seconds between kept frames (the 3D board paints 60 a second, even idle)
  cdp.on('Page.screencastFrame', async f => {
    cdp.send('Page.screencastFrameAck', { sessionId: f.sessionId }).catch(() => {});
    if (frames.length && f.metadata.timestamp - frames.at(-1).t < cap.gap) return;
    const file = path.join(dir, String(frames.length).padStart(6, '0') + '.jpg');
    fs.writeFileSync(file, Buffer.from(f.data, 'base64'));
    frames.push({ file, t: f.metadata.timestamp });
  });
  await cdp.send('Page.startScreencast', { format: 'jpeg', quality: 92, everyNthFrame: 1, maxWidth: 2160, maxHeight: 2160 });
  const t0 = Date.now() / 1000;
  cap.stop = async () => { await cdp.send('Page.stopScreencast').catch(() => {}); return { frames, t0, t1: Date.now() / 1000 }; };
  return cap;
}

// frames (variable timing) → constant 30 fps MP4. crop = [x, y, w, h] in page px (a square fills 1080 x 1080).
// from/to: seconds since the first frame. speed: a number, or t => number (fast through the idle waits of a live take).
function encode({ frames, t1 }, out, { crop, scale = 2, from = 0, to = Infinity, speed = 1 } = {}) {
  const t0 = frames[0].t, sp = typeof speed === 'function' ? speed : () => speed;
  const at = i => (frames[i]?.t ?? t1) - t0;   // a frame shows until the next one
  // a static page sends one frame and then none: its time is read in steps of 0.05 s, each at its own speed
  const len = (a, z) => { let d = 0; for (let x = a; x < z; x += 0.05) d += (Math.min(x + 0.05, z) - x) / sp(x); return d; };
  // framerate 1000: each JPEG's time to the ms (the image default, 25, rounds 60 fps frames to a 0.04 s grid: judder)
  let list = 'ffconcat version 1.0\n', last, total = 0;
  frames.forEach((f, i) => {
    const a = Math.max(at(i), from), z = Math.min(at(i + 1), to), d = len(a, z);
    if (z > a && d >= 0.0005) { list += `file '${f.file}'\noption framerate 1000\nduration ${d.toFixed(4)}\n`; last = f.file; total += d; }
  });
  const lf = out + '.txt'; fs.writeFileSync(lf, list + `file '${last}'\noption framerate 1000\n`);   // the last one twice: concat's rule
  if (crop) { const n = Math.min(crop[2], crop[3], 1080); crop = [Math.round(Math.min(Math.max(0, crop[0]), 1080 - n)), Math.round(Math.min(Math.max(0, crop[1]), 1080 - n)), Math.round(n), Math.round(n)]; }
  const vf = [crop ? `crop=${crop[2] * scale}:${crop[3] * scale}:${crop[0] * scale}:${crop[1] * scale}` : null,
    'scale=1080:1080:flags=lanczos', 'fps=30', 'format=yuv420p'].filter(Boolean).join(',');
  execFileSync('ffmpeg', ['-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', lf, '-vf', vf, '-t', total.toFixed(3),
    '-c:v', 'libx264', '-crf', '16', '-preset', 'slow', '-movflags', '+faststart', out]);
  fs.unlinkSync(lf);
}

// a smooth pointer: an orange dot that glides along an eased curve, presses and ripples on a click
const POINTER = () => addEventListener('DOMContentLoaded', () => {
  const s = document.createElement('style');
  s.textContent = `#tp{position:fixed;left:0;top:0;z-index:2147483647;width:30px;height:30px;margin:-15px 0 0 -15px;border-radius:50%;
    background:rgb(226 133 104/.92);border:4px solid #16191e;pointer-events:none;transition:scale .12s,opacity .35s;opacity:0}
    #tp.down{scale:.72}.tp-ring{position:fixed;z-index:2147483646;width:30px;height:30px;margin:-19px 0 0 -19px;border:4px solid #e28568;
    border-radius:50%;pointer-events:none;animation:tpr .6s ease-out forwards}@keyframes tpr{to{scale:3;opacity:0}}`;
  document.head.appendChild(s);
  const p = document.createElement('div'); p.id = 'tp'; document.body.appendChild(p);
  const pos = JSON.parse(sessionStorage.getItem('tp') || '[540,700]'); p.style.left = pos[0] + 'px'; p.style.top = pos[1] + 'px'; p.pos = pos;
});
async function glide(page, x, y, ms = 900) {   // eased, slightly curved path, drawn by the page itself (every frame)
  await page.evaluate(([x, y, ms]) => new Promise(done => {
    const p = document.getElementById('tp'), [x0, y0] = p.pos, t0 = performance.now(); p.style.opacity = 1; clearTimeout(p.hide);
    const cx = (x0 + x) / 2 + (y - y0) * .15, cy = (y0 + y) / 2 - (x - x0) * .15;   // a gentle arc, like a hand
    const ease = k => k < .5 ? 4 * k * k * k : 1 - Math.pow(-2 * k + 2, 3) / 2;
    (function step(n) { const k = Math.min(1, (n - t0) / ms), e = ease(k), a = 1 - e;
      const px = a * a * x0 + 2 * a * e * cx + e * e * x, py = a * a * y0 + 2 * a * e * cy + e * e * y;
      p.style.left = px + 'px'; p.style.top = py + 'px'; p.pos = [px, py];   // left/top: the press scale stays in place
      sessionStorage.setItem('tp', JSON.stringify(p.pos));                    // the next page starts the dot here
      if (k < 1) requestAnimationFrame(step); else { p.hide = setTimeout(() => p.style.opacity = 0, 1600); done(); } })(t0);
  }), [x, y, ms]);
  await page.mouse.move(x, y);
}
async function press(page) {
  await page.evaluate(() => { const p = document.getElementById('tp'); p.classList.add('down');
    const r = document.createElement('div'); r.className = 'tp-ring'; r.style.left = p.pos[0] + 'px'; r.style.top = p.pos[1] + 'px';
    document.body.appendChild(r); setTimeout(() => { p.classList.remove('down'); r.remove(); }, 650); });
}
async function clickOn(page, locator, ms = 900) {
  const el = page.locator(locator).first(); await el.scrollIntoViewIfNeeded();
  const b = await el.boundingBox(); await glide(page, b.x + b.width / 2, b.y + b.height / 2, ms);
  await page.waitForTimeout(150); await press(page); await page.waitForTimeout(180); await el.click();
}
async function smoothScroll(page, to, ms = 1400) {   // eased scroll drawn by the page (no jumps)
  await page.evaluate(([to, ms]) => new Promise(done => { const y0 = scrollY, t0 = performance.now();
    const y = typeof to === 'number' ? to : document.querySelector(to).getBoundingClientRect().top + scrollY - 20;
    const ease = k => k < .5 ? 4 * k * k * k : 1 - Math.pow(-2 * k + 2, 3) / 2;
    (function s(n) { const k = Math.min(1, (n - t0) / ms); scrollTo(0, y0 + (y - y0) * ease(k)); k < 1 ? requestAnimationFrame(s) : done(); })(t0); }), [to, ms]);
}
module.exports = { LAUNCH, startCapture, encode, POINTER, glide, press, clickOn, smoothScroll };
