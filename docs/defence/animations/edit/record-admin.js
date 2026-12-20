// The admin part of the LinkedIn video, on a LOCAL copy with scripted agents (agents.js): a refund from the click on
// the Simulation page to Done, the robot arm carrying every move. One sharp capture (capture.js), cut into clips.
//   (local site started with Mcp__Clients__agent_*__Key set) ADMIN_EMAIL=… ADMIN_PASSWORD=… node record-admin.js
const { chromium } = require('playwright');
const path = require('path'), fs = require('fs');
const C = require('./capture'), A = require('./agents');
const BASE = (process.env.BASE_URL || 'http://localhost:5180').replace(/\/$/, '');
const clips = path.join(__dirname, 'clips'); fs.mkdirSync(clips, { recursive: true });
const wait = ms => new Promise(r => setTimeout(r, ms));
const MASK = () => addEventListener('DOMContentLoaded', () => {
  const s = document.createElement('style'); s.textContent = '.menu-who,.nav .chip,[data-private]{filter:blur(6px)!important}'; document.head.appendChild(s); });

async function toBoard(page) {   // after the page settles (the 3D board lays out late): heading at the top, checked
  await wait(1200);
  for (let i = 0; i < 10; i++) {
    await page.evaluate(() => { const h = document.getElementById('board-title'); scrollTo(0, h.getBoundingClientRect().top + scrollY - 12); });
    await wait(300);
    if (Math.abs(await page.evaluate(() => document.getElementById('board-title').getBoundingClientRect().top - 12)) < 4) return;
  }
  console.log('board: could not scroll it to the top');
}

(async () => {
  const b = await chromium.launch({ args: ['--force-device-scale-factor=2'] });   // else the screencast sends 1080 px frames
  const ctx = await b.newContext({ viewport: { width: 1080, height: 1080 }, deviceScaleFactor: 2 });
  await ctx.addInitScript(MASK); await ctx.addInitScript(C.POINTER);
  const page = await ctx.newPage();
  await page.goto(BASE + '/Identity/Account/Login');   // off camera
  await page.fill('#Input_Email', process.env.ADMIN_EMAIL); await page.fill('#Input_Password', process.env.ADMIN_PASSWORD);
  await page.click('form button[type=submit]'); await page.waitForLoadState();
  await A.checkIn(A.ALL);
  const ticker = setInterval(() => A.checkIn(A.ALL), 20000);   // like hermes/inbox.sh: the lights stay on

  await page.goto(BASE + '/Admin/Simulation'); await page.waitForLoadState('networkidle');
  const cap = await C.startCapture(page, path.join(clips, 'frames'));
  const marks = {}, mark = n => { marks[n] = cap.frames.length; console.log('mark', n); };
  const crops = {};
  // 1. a made-up customer pays and asks for the money back
  const btn = page.locator('button:has-text("A customer wants a refund")');
  await btn.evaluate(e => e.closest('section, .card').scrollIntoView({ block: 'center' })); await wait(500);
  const sc = await btn.evaluate(e => { const r = e.closest('section, .card').getBoundingClientRect(); return [r.x, r.y, r.width, r.height]; });
  { const n = Math.max(sc[2], sc[3]) + 120; crops.sim = [sc[0] + sc[2] / 2 - n / 2, sc[1] + sc[3] / 2 - n / 2, n, n]; }
  mark('sim'); await wait(1200);
  await C.clickOn(page, 'button:has-text("A customer wants a refund")', 1100); await wait(900);
  mark('sim-end'); await page.waitForLoadState(); await wait(1300);
  // 2. the Office: the orchestrator triages, Finance asks Marieke; the arm carries each move
  await page.goto(BASE + '/Admin/Office'); await page.waitForLoadState();
  await toBoard(page); await wait(2500);
  const boardCrop = async () => { const ob = await page.locator('.office-board').boundingBox(); const n = ob.width + 8; return [ob.x - 4, ob.y + ob.height / 2 - n / 2, n, n]; };
  crops.board = await boardCrop(); mark('board1');
  const work = await A.call('agent-orchestrator', 'my_work', {});
  const ids = [...work.matchAll(/\(caseId (\d+)\) \[New\] <data>([^<]*)<\/data>/g)].map(m => ({ id: +m[1], title: m[2] }));
  const refund = ids.filter(c => /money back/i.test(c.title)).at(-1), others = ids.filter(c => c !== refund);
  const routes = [[/invoice/i, 'Finance'], [/log in|access/i, 'IT'], [/which course/i, 'Support'], [/plan|service/i, 'Support']];
  const dept = t => (routes.find(([r]) => r.test(t)) || [0, 'Support'])[1];
  await wait(1500);
  await A.call('agent-orchestrator', 'hand_off', { caseId: refund.id, department: 'Finance', note: 'The customer wants their money back: a refund.' }); await wait(7000);
  for (const c of others.slice(0, 2)) { await A.call('agent-orchestrator', 'hand_off', { caseId: c.id, department: dept(c.title), note: 'Triage: yours.' }); await wait(6000); }
  await A.call('agent-finance', 'take', { caseId: refund.id }); await wait(6500);
  const acct = await A.call('agent-finance', 'customer_account', { caseId: refund.id });
  const order = +(acct.match(/order #?(\d+)/i) || [])[1];
  await A.call('agent-finance', 'ask_marieke', { caseId: refund.id, what: 'Refund the order: the customer asked the same day and watched nothing.',
    why: 'Asked within 14 days, no lesson watched.', refundOrderId: order }); await wait(9000);
  mark('board1-end');
  // 3. Marieke approves
  await page.goto(BASE + '/Admin/Approvals'); await page.waitForLoadState();
  const card = page.locator('article.card').filter({ hasText: 'Refund an order' }).first(); await card.scrollIntoViewIfNeeded();
  await wait(600); const cb = await card.boundingBox(); const n = Math.max(cb.width + 200, 680);
  crops.approve = [cb.x + cb.width / 2 - n / 2 + 60, cb.y + cb.height / 2 - n / 2 - 40, n, n];
  mark('approve'); await wait(1300);
  await C.clickOn(page, 'article.card:has-text("Refund an order") >> button:has-text("Approve")', 1200);
  await page.waitForLoadState(); await wait(2600);
  mark('approve-end');
  // 4. back on the board: the arm brings the case back to Finance, then Support replies and closes it
  await page.goto(BASE + '/Admin/Office'); await page.waitForLoadState();
  await toBoard(page); await wait(800);
  crops.board2 = await boardCrop(); mark('board2'); await wait(6500);
  await A.call('agent-finance', 'hand_off', { caseId: refund.id, department: 'Support', note: 'Marieke approved; the refund ran. Please tell the customer.' }); await wait(6500);
  await A.call('agent-support', 'take', { caseId: refund.id }); await wait(5000);
  await A.call('agent-support', 'reply_to_ticket', { caseId: refund.id, reply: 'Your refund is done and your access has ended. Sorry the course was not what you needed.', asksCustomer: false });
  await wait(1500);
  await A.call('agent-support', 'close', { caseId: refund.id, note: 'Refunded and answered.' }); await wait(8000);
  mark('end');
  clearInterval(ticker);
  const rec = await cap.stop(); await b.close();
  fs.writeFileSync(path.join(clips, 'take.json'), JSON.stringify({ rec, marks, crops }));   // re-cut without a new take: recut.js
  const t = n => rec.frames[Math.min(marks[n], rec.frames.length - 1)].t - rec.frames[0].t;
  const cut = (name, a, z, crop) => { C.encode(rec, path.join(clips, name + '.mp4'), { crop, from: t(a), to: t(z) }); console.log('clip', name, (t(z) - t(a)).toFixed(1) + 's'); };
  cut('a1-simulation', 'sim', 'sim-end', crops.sim);
  cut('a2-board-triage', 'board1', 'board1-end', crops.board);
  cut('a3-approve', 'approve', 'approve-end', crops.approve);
  cut('a4-board-done', 'board2', 'end', crops.board2);
})();
