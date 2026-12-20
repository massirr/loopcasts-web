// Renders edit.html to out/loopcasts-linkedin.mp4 (1080 x 1080, 30 fps, 56 s), frame by frame like ../render.js.
//   node render-edit.js                      → silent video
//   MUSIC=/path/to/track.m4a node render-edit.js   → with that music under it (the cuts follow a 120 BPM track)
// A small local web server serves the animations folder, so the page may drive the diagrams iframe.
const { chromium } = require('playwright');
const { execFileSync } = require('child_process');
const fs = require('fs'), path = require('path'), http = require('http');
const FPS = 30, dir = path.join(__dirname, '..'), out = path.join(dir, 'out'), frames = path.join(out, 'edit-frames');
const types = { '.html': 'text/html', '.png': 'image/png', '.json': 'application/json', '.js': 'text/javascript' };
const server = http.createServer((q, r) => { const f = path.join(dir, decodeURIComponent(q.url.split('?')[0]));
  if (!f.startsWith(dir) || !fs.existsSync(f)) { r.writeHead(404); return r.end(); }
  r.writeHead(200, { 'Content-Type': types[path.extname(f)] || 'application/octet-stream' }); fs.createReadStream(f).pipe(r); });
(async () => {
  await new Promise(r => server.listen(0, '127.0.0.1', r));
  fs.rmSync(frames, { recursive: true, force: true }); fs.mkdirSync(frames, { recursive: true });
  const b = await chromium.launch();
  const p = await (await b.newContext({ viewport: { width: 1080, height: 1080 } })).newPage();
  p.on('pageerror', e => console.error('page error:', e.message));
  await p.goto(`http://127.0.0.1:${server.address().port}/edit/edit.html?frame=1`);
  const dur = await p.evaluate(() => window.ready);
  const from = Number(process.env.FROM || 0), to = Number(process.env.TO || dur);
  const stage = p.locator('#stage');
  for (let f = Math.round(from * FPS), i = 0; f < Math.round(to * FPS); f++, i++) {
    await p.evaluate(t => renderAt(t), f / FPS);
    await stage.screenshot({ path: path.join(frames, String(i).padStart(5, '0') + '.png') });
  }
  await b.close(); server.close();
  const file = path.join(out, process.env.OUT || 'loopcasts-linkedin.mp4');
  const audio = process.env.MUSIC ? ['-i', process.env.MUSIC, '-map', '0:v', '-map', '1:a', '-c:a', 'aac', '-b:a', '192k', '-shortest'] : [];
  execFileSync('ffmpeg', ['-y', '-loglevel', 'error', '-framerate', String(FPS), '-i', path.join(frames, '%05d.png'), ...audio,
    '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-crf', '17', '-movflags', '+faststart', file]);
  fs.rmSync(frames, { recursive: true });
  console.log('done:', file);
})();
