// Joins everything into out/loopcasts-linkedin.mp4 (1080 x 1080, 30 fps): the live site, the four diagram animations,
// the local admin demo (with a "demo data" badge) and the live-test card, with short crossfades.
//   node compose.js                         → silent        MUSIC=track.m4a node compose.js → with music (looped, faded out)
const { chromium } = require('playwright');
const { execFileSync } = require('child_process');
const fs = require('fs'), path = require('path');
const here = __dirname, clips = path.join(here, 'clips'), out = path.join(here, '..', 'out');
const XF = 0.45;   // crossfade, seconds
const ff = args => execFileSync('ffmpeg', ['-y', '-loglevel', 'error', ...args]);
const dur = f => +execFileSync('ffprobe', ['-v', 'error', '-show_entries', 'format=duration', '-of', 'csv=p=0', f]).toString();
const FONT = '<link href="https://fonts.googleapis.com/css2?family=Manrope:wght@600;800&display=swap" rel="stylesheet">';
const PAPER = 'background:#f4f4f2 radial-gradient(rgba(22,25,30,.14) 1.5px,transparent 1.6px) 1px 1px/22px 22px';
const box = (bg, size, extra = '') => `display:inline-block;padding:22px 30px;border:3px solid #16191e;box-shadow:10px 10px 0 #16191e;background:${bg};font-weight:800;font-size:${size}px;letter-spacing:-2px;line-height:1.02;${extra}`;

async function stills() {   // the live-test card and the badge, drawn by the browser in the deck's style
  const b = await chromium.launch(), p = await b.newPage({ viewport: { width: 1080, height: 1080 } });
  await p.setContent(`${FONT}<body style="margin:0;font-family:Manrope"><div id="s" style="width:1080px;height:1080px;${PAPER};position:relative">
    <div style="position:absolute;left:60px;top:56px;padding:8px 15px;border:3px solid #16191e;background:#e28568;font-weight:800;font-size:17px;letter-spacing:1px">LIVE TEST · 12 DECEMBER</div>
    <div style="position:absolute;left:60px;top:170px;${box('#fff', 52, 'letter-spacing:-1px')}">From request to closed case</div>
    <div style="position:absolute;left:60px;top:340px;${box('#e28568', 120, 'letter-spacing:-4px')}">About<br>10 minutes.</div>
    <div style="position:absolute;left:60px;top:690px;${box('#ecaa4f', 64)}">One human click.</div></div></body>`);
  await p.evaluate(() => document.fonts.ready); await p.locator('#s').screenshot({ path: path.join(clips, 'card.png') });
  await p.setContent(`${FONT}<body style="margin:0;background:transparent;font-family:Manrope"><div id="s" style="display:inline-block;padding:9px 16px;border:3px solid #16191e;
    box-shadow:5px 5px 0 #16191e;background:#b0c9e2;font-weight:800;font-size:22px">Demo data: a local copy, a made-up customer</div></body>`);
  await p.evaluate(() => document.fonts.ready); await p.locator('#s').screenshot({ path: path.join(clips, 'badge.png'), omitBackground: true });
  await b.close();
}

(async () => {
  await stills();
  const N = (i, src, { from = 0, to, speed = 1, badge = false, still } = {}) => {   // one part, normalised
    const o = path.join(clips, `seg-${i}.mp4`);
    const input = still ? ['-loop', '1', '-t', String(still), '-i', src] : [...(from ? ['-ss', String(from)] : []), ...(to ? ['-to', String(to)] : []), '-i', src];
    const v = `setpts=(PTS-STARTPTS)/${speed},scale=1080:1080,fps=30,format=yuv420p`;
    const fc = badge ? `[0:v]${v}[b];[b][1:v]overlay=W-w-36:36[v]` : `[0:v]${v}[v]`;
    ff([...input, ...(badge ? ['-i', path.join(clips, 'badge.png')] : []), '-filter_complex', fc, '-map', '[v]', '-an',
      '-c:v', 'libx264', '-crf', '16', '-preset', 'slow', o]);
    return o;
  };
  const D = p => path.join(out, p);
  const parts = [
    N(1, path.join(clips, 's1-site.mp4'), { speed: 1.35 }),              // the shop, the order form (not sent)
    N(2, D('scene-2.mp4')),                                               // what happens after "Continue to payment"
    N(3, D('scene-1.mp4')),                                               // the big picture
    N(4, D('scene-3.mp4')),                                               // the agents share a board
    N(5, path.join(clips, 'a1-simulation.mp4'), { to: 2.3, badge: true }),
    N(6, path.join(clips, 'a2-board-triage.mp4'), { speed: 2.4, badge: true }),   // triage → Finance → asks Marieke: the arm carries it
    N(7, path.join(clips, 'a3-approve.mp4'), { to: 3.3, badge: true }),           // Marieke approves
    N(8, path.join(clips, 'a4-board-done.mp4'), { speed: 2.4, badge: true }),     // back to Finance → Support → Done
    N(9, path.join(clips, 'card.png'), { still: 4.5 }),
    N(10, D('scene-4.mp4')),
  ];
  const ds = parts.map(dur);
  let fc = '', last = '[0:v]', t = 0;
  for (let i = 1; i < parts.length; i++) {
    t += ds[i - 1] - XF;
    const o = i === parts.length - 1 ? '[v]' : `[x${i}]`;
    fc += `${last}[${i}:v]xfade=transition=fade:duration=${XF}:offset=${t.toFixed(3)}${o};`;
    last = o;
  }
  const total = t + ds.at(-1);
  const music = process.env.MUSIC ? ['-stream_loop', '-1', '-i', process.env.MUSIC] : [];
  const audio = process.env.MUSIC ? `[${parts.length}:a]atrim=0:${total.toFixed(2)},afade=t=in:d=0.5,afade=t=out:st=${(total - 2.5).toFixed(2)}:d=2.5[a]` : '';
  ff([...parts.flatMap(p => ['-i', p]), ...music, '-filter_complex', fc + audio, '-map', '[v]', ...(audio ? ['-map', '[a]', '-c:a', 'aac', '-b:a', '192k'] : []),
    '-c:v', 'libx264', '-crf', '17', '-preset', 'slow', '-pix_fmt', 'yuv420p', '-movflags', '+faststart', process.env.OUT || path.join(out, 'loopcasts-linkedin.mp4')]);
  parts.forEach(p => fs.unlinkSync(p));
  console.log('done', total.toFixed(1) + 's', ds.map(d => d.toFixed(1)).join(' + '));
})();
