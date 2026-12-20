// Renders diagrams.html to MP4: every scene frame by frame (30 fps, 1080 x 1080), then all scenes in one file.
// Needs Node + Playwright (Chromium) and ffmpeg. Run: node render.js   → out/scene-1.mp4 … out/loopcasts-diagrams.mp4
const { chromium } = require('playwright');
const { execFileSync } = require('child_process');
const fs = require('fs'), path = require('path');
const FPS = 30, out = path.join(__dirname, 'out'), frames = path.join(out, 'frames');
(async () => {
  fs.mkdirSync(frames, { recursive: true });
  const b = await chromium.launch();
  const p = await (await b.newContext({ viewport: { width: 1080, height: 1080 } })).newPage();
  await p.goto('file://' + path.join(__dirname, 'diagrams.html') + '?frame=1');
  await p.evaluate(() => document.fonts.ready);
  const durations = await p.evaluate(() => window.sceneDurations);
  const list = [];
  for (let s = 0; s < durations.length; s++) {
    fs.readdirSync(frames).forEach(f => fs.unlinkSync(path.join(frames, f)));
    const n = Math.round(durations[s] * FPS);
    for (let f = 0; f < n; f++) {
      await p.evaluate(([s, t]) => renderAt(s, t), [s, f / FPS]);
      await p.screenshot({ path: path.join(frames, String(f).padStart(4, '0') + '.png') });
    }
    const file = path.join(out, `scene-${s + 1}.mp4`);
    execFileSync('ffmpeg', ['-y', '-loglevel', 'error', '-framerate', String(FPS), '-i', path.join(frames, '%04d.png'),
      '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-crf', '18', '-movflags', '+faststart', file]);
    list.push(`file '${file}'`); console.log('scene', s + 1, n, 'frames');
  }
  await b.close();
  fs.writeFileSync(path.join(out, 'list.txt'), list.join('\n'));
  execFileSync('ffmpeg', ['-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', path.join(out, 'list.txt'), '-c', 'copy', path.join(out, 'loopcasts-diagrams.mp4')]);
  fs.rmSync(frames, { recursive: true }); fs.unlinkSync(path.join(out, 'list.txt'));
  console.log('done:', path.join(out, 'loopcasts-diagrams.mp4'));
})();
