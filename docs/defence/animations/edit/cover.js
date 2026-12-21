// The LinkedIn cover (1080 x 1080): title on top, a sharp frame of the board (the arm at work) below it, nothing on top
// of the board. The frame comes from the last admin take (2x JPEG, cropped like the clip):
//   node cover.js clips/frames/002150.jpg      → ../out/loopcasts-linkedin-cover.png
const { chromium } = require('playwright');
const fs = require('fs'), path = require('path');
const frame = path.resolve(process.argv[2]), [x, y, w] = JSON.parse(fs.readFileSync(path.join(__dirname, 'clips', 'take.json'))).crop;
// same look as compose.js (the deck's style)
const FONT = '<link href="https://fonts.googleapis.com/css2?family=Manrope:wght@600;800&display=swap" rel="stylesheet">';
const PAPER = 'background:#f4f4f2 radial-gradient(rgba(22,25,30,.14) 1.5px,transparent 1.6px) 1px 1px/22px 22px';
const box = (bg, size, extra = '') => `display:inline-block;padding:18px 26px;border:3px solid #16191e;box-shadow:10px 10px 0 #16191e;background:${bg};font-weight:800;font-size:${size}px;letter-spacing:-2px;line-height:1.02;${extra}`;

(async () => {
  const b = await chromium.launch(), p = await b.newPage({ viewport: { width: 1080, height: 1080 }, deviceScaleFactor: 1 });
  const img = 'data:image/jpeg;base64,' + fs.readFileSync(frame).toString('base64');
  const W = 940, H = Math.round(W * 560 / w), T = 270;   // the heading and the board: the top 560 px of the clip's crop
  await p.setContent(`${FONT}<body style="margin:0;font-family:Manrope"><div id="s" style="width:1080px;height:1080px;${PAPER};position:relative">
    <div style="position:absolute;left:50px;top:40px;${box('#e28568', 70)}">6 AI agents. 1 board.<br>1 human.</div>
    <div style="position:absolute;left:50px;top:${T}px;width:${W}px;height:${H}px;border:3px solid #16191e;box-shadow:10px 10px 0 #16191e;
      background:url(${img}) -${x * 2 * W / (w * 2)}px -${y * 2 * W / (w * 2)}px / ${2160 * W / (w * 2)}px auto no-repeat"></div>
    <div style="position:absolute;left:50px;top:${T + H + 28}px;${box('#a8d5a2', 30, 'letter-spacing:-0.5px;box-shadow:6px 6px 0 #16191e')}">LoopCasts · a school project</div>
    <div style="position:absolute;right:50px;top:${T + H + 36}px;padding:9px 16px;border:3px solid #16191e;box-shadow:5px 5px 0 #16191e;
      background:#b0c9e2;font-weight:800;font-size:20px">Demo data: a local copy, a made-up customer</div></div></body>`);
  await p.evaluate(() => document.fonts.ready);
  await p.locator('#s').screenshot({ path: path.join(__dirname, '..', 'out', 'loopcasts-linkedin-cover.png') });
  await b.close();
})();
