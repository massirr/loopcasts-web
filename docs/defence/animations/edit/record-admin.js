// The admin part of the LinkedIn video, ONE continuous take in one frame (the board's square, on every page): a refund
// from the click on the Simulation page to Done. Marieke scrolls up to "Waiting for you", opens the request, approves,
// and is back on the board while the arm carries the case on. A page change follows a visible click; only the frames of
// the page loading are left out. The arm's moves play at ARM x, each wait between them takes WAIT s on screen.
//   LOCAL copy, scripted agents (agents.js; the local site started with Mcp__Clients__agent_*__Key set):
//     ADMIN_EMAIL=… ADMIN_PASSWORD=… node record-admin.js
//   LIVE site, the real Hermes agents (hermes-vm on): nothing scripted, it waits and watches
//     LIVE=1 ADMIN_EMAIL=… ADMIN_PASSWORD=… node record-admin.js
//   cut the last take again (clips/take.json + clips/frames), e.g. after changing ARM or WAIT: node record-admin.js recut
const { chromium } = require('playwright');
const path = require('path'), fs = require('fs');
const C = require('./capture'), A = require('./agents');
const LIVE = process.env.LIVE === '1';
const BASE = (process.env.BASE_URL || (LIVE ? 'https://loopcasts-koze.azurewebsites.net' : 'http://localhost:5180')).replace(/\/$/, '');
const clips = path.join(__dirname, 'clips'); fs.mkdirSync(clips, { recursive: true });
const wait = ms => new Promise(r => setTimeout(r, ms));
const now = () => Date.now() / 1000;
const ARM = 2, WAIT = 0.8;   // 2: every second frame of a 60 fps take, evenly. Tune here, then `node record-admin.js recut`: no new take needed
// every page, before it draws: privacy (e-mail addresses → admin@example.com, the account chip blurred; the approver's
// address shows under "Recently decided") and a steady frame (no support line in it, the feed at its full height so the
// board never shifts, room below so the board can always scroll to the top of the screen)
const MASK = () => {
  const SAFE = /@(example\.(com|org|net)|loopcasts\.example|simulated\.invalid)$/i, EMAIL = /[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}/gi;
  const mask = root => { const w = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    for (let n; (n = w.nextNode());) { const v = n.nodeValue.replace(EMAIL, m => SAFE.test(m) ? m : 'admin@example.com'); if (v !== n.nodeValue) n.nodeValue = v; } };
  addEventListener('DOMContentLoaded', () => {
    const s = document.createElement('style');
    s.textContent = '.menu-who,.nav .chip,[data-private]{filter:blur(6px)!important}.support{visibility:hidden}#office-feed{height:340px}body{padding-bottom:100vh!important}';
    document.head.appendChild(s);
    mask(document.body);
    new MutationObserver(ms => ms.forEach(m => { if (m.type === 'characterData') mask(m.target.parentNode); else m.addedNodes.forEach(n => mask(n.nodeType === 3 ? n.parentNode : n)); }))
      .observe(document.body, { childList: true, subtree: true, characterData: true });
  });
};
async function until(what, test, minutes, every = 10000) {   // LIVE: the agents take their own time
  console.log('waiting for', what);
  for (const end = Date.now() + minutes * 60000; Date.now() < end; await wait(every)) { const v = await test(); if (v) return v; }
  throw new Error(`no ${what} after ${minutes} min: are the agents running (hermes-vm, Admin › Office lights)?`);
}

// the take → clips/a-admin.mp4: real time where fixed says so, a cut where a page loaded, ARM x while the arm works, and
// each wait in between squeezed to WAIT seconds, however long it was
function cutTake({ rec, start, end, crop, fixed, busy }) {
  const t0 = rec.frames[0].t, rel = ([a, z, s]) => [a - t0, z - t0, s];
  const F = fixed.map(rel), W = busy.map(rel), from = start - t0, to = end - t0, taken = [...F, ...W];
  const speed = x => {
    const f = F.find(([a, z]) => x >= a && x < z); if (f) return f[2];
    if (W.some(([a, z]) => x >= a && x < z)) return ARM;
    const a = Math.max(from, ...taken.filter(v => v[1] <= x).map(v => v[1])), z = Math.min(to, ...taken.filter(v => v[0] > x).map(v => v[0]));
    return Math.max(ARM, (z - a) / WAIT);
  };
  C.encode(rec, path.join(clips, 'a-admin.mp4'), { crop, from, to, speed });
  console.log('clip a-admin', `${(to - from).toFixed(0)} s recorded`);
}

(async () => {
  if (process.argv[2] === 'recut') return cutTake(JSON.parse(fs.readFileSync(path.join(clips, 'take.json'))));
  const b = await chromium.launch(C.LAUNCH);
  const ctx = await b.newContext({ viewport: { width: 1080, height: 1080 }, deviceScaleFactor: 2 });
  await ctx.addInitScript(MASK); await ctx.addInitScript(C.POINTER);
  const page = await ctx.newPage();
  await page.goto(BASE + '/Identity/Account/Login');   // off camera
  await page.fill('#Input_Email', process.env.ADMIN_EMAIL); await page.fill('#Input_Password', process.env.ADMIN_PASSWORD);
  await page.click('form button[type=submit]'); await page.waitForLoadState();
  if (!LIVE) await A.checkIn(A.ALL);
  const ticker = LIVE ? null : setInterval(() => A.checkIn(A.ALL), 20000);   // like hermes/inbox.sh: the lights stay on
  // the "Refund an order" requests now on Approvals (same login as the page): ours is the one that is new later
  const refunds = async () => [...(await (await ctx.request.get(BASE + '/Admin/Approvals')).text()).matchAll(/id="prop-(\d+)">Refund an order</g)].map(m => m[1]);
  const before = await refunds();

  // busy = the arm at work, in epoch seconds, as seen on the page: a card's label that moves (the carried card, or cards
  // making room), from 2 s before (the arm reaching) to 2.5 s after (it drops the card and goes back). The board's own
  // poll tells when a card changes place or a new one pops in: hot = full frame rate, the arm starts in a moment.
  let cols = null, board = null, hot = 0, onBoard = false, moving = null, last = '', looking = false, calm = 0;
  const busy = [];
  page.on('response', async r => {
    if (!r.url().includes('handler=State')) return;
    const s = await r.json().catch(() => null); if (!s?.lanes) return;
    const next = new Map(s.lanes.flatMap(l => l.cards.map(c => [c.key, l.key + ' ' + c.column])));
    if (cols && [...next].some(([k, v]) => cols.get(k) !== v)) { hot = now() + 4; busy.push([now() - 0.3, now() + 2]); }
    cols = next; board = s;
  });
  const watch = setInterval(async () => {
    if (looking) return; looking = true;
    const sig = await page.evaluate(() => [...document.querySelectorAll('[class*=lbl-card]')]
      .map(e => Math.round(parseFloat(e.style.left)) + ',' + Math.round(parseFloat(e.style.top))).join(';')).catch(() => '');
    const t = now();
    if (sig && last && sig !== last) { if (moving) moving[1] = t; else moving = [t - 2, t]; }
    else if (moving && t - moving[1] > 0.6) { busy.push([moving[0], moving[1] + 2.5]); calm = moving[1] + 3; moving = null; }
    last = sig; looking = false;
  }, 250);
  const settle = async () => { await wait(5000); while (moving || now() < hot || now() < Math.max(0, ...busy.map(b => b[1]))) await wait(500); };   // one more poll, then the arm rests
  // fixed = [from, to, speed] in epoch seconds: real time (clicks, scrolls, reading) or CUT (a page loading: left out)
  const CUT = 1e4, fixed = [];
  const span = speed => async fn => { const a = now(); const r = await fn(); fixed.push([a, now(), speed]); return r; };
  const real = span(1), cut = span(CUT);
  // the site's sticky header (64 px, with the account name) stays above the frame: scroll targets land just below it
  const below = sel => page.evaluate(sel => document.querySelector(sel).getBoundingClientRect().top + scrollY - document.querySelector('header.nav').getBoundingClientRect().bottom - 16, sel);
  const glideTo = async (sel, ms) => C.smoothScroll(page, await below(sel), ms);
  const toOffice = async () => {   // the top first (Waiting for you, the latest steps), then down to the board as it moves
    await cut(async () => { await Promise.all([page.waitForResponse(r => r.url().includes('handler=State')), page.goto(BASE + '/Admin/Office')]); await wait(1000); });
    await real(async () => { await wait(900); await glideTo('#board-title', 1500); await wait(200); });
  };
  const flash = () => cut(async () => { const f = page.locator('.flash-ok'); await f.waitFor(); await f.evaluate(e => e.scrollIntoView({ block: 'center' })); await wait(300); });

  await page.goto(BASE + '/Admin/Simulation'); await page.waitForLoadState('networkidle');
  const btn = 'button:has-text("A customer wants a refund")';
  await page.locator(btn).evaluate(e => e.closest('section, .card').scrollIntoView({ block: 'center' }));
  const cap = await C.startCapture(page, path.join(clips, 'frames'));
  const thin = setInterval(() => { cap.gap = onBoard && !moving && now() > hot && now() > calm ? 0.5 : 0; }, 250);   // a still board: 2 frames a second (the arm reaching for the next card, or going back, is never still)
  await wait(300); const start = now();
  // 1. a made-up customer pays and asks for the money back
  await real(async () => { await wait(1200); await C.clickOn(page, btn, 1100); });   // the press shows before the click; the new page is the cut's
  await flash();
  const ticket = (await page.locator('.flash-ok').textContent()).match(/\((T-\d+)\)/)[1];   // "… asks for the money back (T-15)."
  console.log('ticket', ticket);
  await real(() => wait(2800));   // read it: who paid for what, and that the Office shows the rest
  // 2. the Office: the orchestrator triages, Finance asks Marieke; the arm carries each move
  await toOffice();
  const ob = await page.locator('.office-board').boundingBox(), top = await page.evaluate(() => document.querySelector('header.nav').getBoundingClientRect().bottom), n = ob.width + 8;
  const crop = [ob.x - 4, top + 2, n, n];   // the frame of the whole take: below the header, the board's heading at the top
  onBoard = true;
  let finish;
  if (!LIVE) {
    const work = await A.call('agent-orchestrator', 'my_work', {});
    const ids = [...work.matchAll(/\(caseId (\d+)\) \[New\] <data>([^<]*)<\/data>/g)].map(m => ({ id: +m[1], title: m[2] }));
    const refund = ids.find(c => c.title.startsWith(ticket + ':')), others = ids.filter(c => c !== refund);
    const routes = [[/invoice/i, 'Finance'], [/log in|access/i, 'IT'], [/which course/i, 'Support'], [/plan|service/i, 'Support']];
    const dept = t => (routes.find(([r]) => r.test(t)) || [0, 'Support'])[1];
    await wait(1500);
    await A.call('agent-orchestrator', 'hand_off', { caseId: refund.id, department: 'Finance', note: 'The customer wants their money back: a refund.' }); await wait(7000);
    for (const c of others.slice(0, 2)) { await A.call('agent-orchestrator', 'hand_off', { caseId: c.id, department: dept(c.title), note: 'Triage: yours.' }); await wait(6000); }
    await A.call('agent-finance', 'take', { caseId: refund.id }); await wait(6500);
    const acct = await A.call('agent-finance', 'customer_account', { caseId: refund.id });
    const order = +(acct.match(/order #?(\d+)/i) || [])[1];
    await A.call('agent-finance', 'ask_marieke', { caseId: refund.id, what: 'Refund the order: the customer asked the same day and watched nothing.',
      why: 'Asked within 14 days, no lesson watched.', refundOrderId: order });
    finish = async () => {   // 4b. scripted: Finance hands it to Support, Support replies and closes
      await wait(3000);
      await A.call('agent-finance', 'hand_off', { caseId: refund.id, department: 'Support', note: 'Marieke approved; the refund ran. Please tell the customer.' }); await wait(6500);
      await A.call('agent-support', 'take', { caseId: refund.id }); await wait(5000);
      await A.call('agent-support', 'reply_to_ticket', { caseId: refund.id, reply: 'Your refund is done and your access has ended. Sorry the course was not what you needed.', asksCustomer: false });
      await wait(1500);
      await A.call('agent-support', 'close', { caseId: refund.id, note: 'Refunded and answered.' });
    };
  }
  const request = await until('a new "Refund an order" request on Approvals', async () => (await refunds()).find(id => !before.includes(id)), LIVE ? 12 : 0.5, LIVE ? 10000 : 1000);
  await settle();   // the arm puts the card under "Waiting for Marieke"
  onBoard = false;
  // 3. Marieke sees the request under "Waiting for you", opens it and approves (this request, not an older one)
  const mine = `article.card:has(#prop-${request})`;
  await real(async () => {
    await glideTo('.office-top', 1500); await wait(700);
    await C.clickOn(page, `#office-waiting a[href$="#prop-${request}"]`, 1000);
  });
  await cut(async () => { await page.locator(mine).waitFor(); await page.waitForLoadState('load'); await wait(400);   // after the page's own jump to #prop-…
    await page.locator(mine).evaluate(e => e.scrollIntoView({ block: 'center' })); await wait(400); });
  await real(async () => { await wait(1600); await C.clickOn(page, `${mine} >> button:has-text("Approve")`, 1200); });
  await flash();
  await real(() => wait(2600));   // "Order #… refunded"
  // 4. back on the board: the arm brings the case back to Finance, then Support replies and closes it
  await toOffice();
  onBoard = true;
  if (LIVE) await until(`${ticket} under "Done today"`, () => board?.lanes.some(l => l.cards.some(c => c.title.startsWith(ticket + ':') && c.column === 'Done')), 10, 2000);
  else await finish();
  await settle();
  const end = now();
  clearInterval(ticker); clearInterval(thin); clearInterval(watch);
  const rec = await cap.stop(); await b.close();

  const take = { rec, start, end, crop, fixed, busy };
  fs.writeFileSync(path.join(clips, 'take.json'), JSON.stringify(take));
  cutTake(take);
})();
