// Records the intro: a scripted walk through the live site, then the Office board with the agents at work, then
// Marieke approving. Run it on your laptop (this needs the live site), see intro-guide.md.
//
//   ADMIN_EMAIL=… ADMIN_PASSWORD=… node record-tour.js            → out/intro-1-site.webm, -2-office.webm, -3-approve.webm
//   BASE_URL=http://localhost:5180 … node record-tour.js           → try it on your own machine first
//   PARTS=4,2,3 OFFICE_SECONDS=120 REFUND=1 APPROVE=1 …          → the admin video: dashboard + simulation start, board, approval, board again
//   AFTER_SECONDS=60 …                                              → stay longer on the board after Approve (default 20)
//   OFFICE_SECONDS=480 APPROVE=1 SIZE=1920x1080 PARTS=2,3 …        → longer board shot, really click Approve, 16:9, some parts
//
// Privacy: every page gets a mask before it draws (addInitScript): e-mail addresses become "customer@example.com",
// the "Signed in as" line and the account chip are blurred, password fields never show. The mask only changes what
// the camera sees, never the data. The script never opens Connections (keys), Customers or the Audit log.
// Credentials come from environment variables only: never write them in this file.
const { chromium } = require('playwright');
const fs = require('fs'), path = require('path');

const BASE = (process.env.BASE_URL || 'https://loopcasts-koze.azurewebsites.net').replace(/\/$/, '');
const [W, H] = (process.env.SIZE || '1080x1080').split('x').map(Number);
const OFFICE_SECONDS = Number(process.env.OFFICE_SECONDS || 60);
const APPROVE = process.env.APPROVE === '1';
const PARTS = (process.env.PARTS || '1,2,3').split(',').map(Number);   // e.g. PARTS=2 → only another board shot
const out = path.join(__dirname, 'out');

// ---- what runs inside every page: the privacy mask and a visible mouse pointer (videos show no cursor) ----
const PAGE_SETUP = () => {
  const SAFE = /@(example\.(com|org|net)|loopcasts\.example)$/i;
  const EMAIL = /[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}/gi;
  const mask = root => {
    const walk = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    for (let n; (n = walk.nextNode());)
      if (EMAIL.test(n.nodeValue)) n.nodeValue = n.nodeValue.replace(EMAIL, m => SAFE.test(m) ? m : 'customer@example.com');
    root.querySelectorAll?.('input').forEach(i => { if (i.type !== 'password' && EMAIL.test(i.value) && !SAFE.test(i.value)) i.value = 'customer@example.com'; });
  };
  addEventListener('DOMContentLoaded', () => {
    const css = document.createElement('style');
    css.textContent = `.menu-who, .nav .chip, [data-private] { filter: blur(6px) !important; }
      input[type=password] { -webkit-text-security: disc !important; }
      #tour-cursor { position: fixed; z-index: 99999; width: 22px; height: 22px; margin: -11px 0 0 -11px; border-radius: 50%;
        background: rgb(226 133 104 / .85); border: 3px solid #16191e; pointer-events: none; transition: transform .12s; }
      #tour-cursor.down { transform: scale(.7); }`;
    document.head.appendChild(css);
    mask(document.body);
    new MutationObserver(ms => ms.forEach(m => m.addedNodes.forEach(n => mask(n.nodeType === 3 ? n.parentNode : n))))
      .observe(document.body, { childList: true, subtree: true, characterData: true });
    const c = document.createElement('div'); c.id = 'tour-cursor'; c.style.left = '50%'; c.style.top = '50%'; document.body.appendChild(c);
    addEventListener('mousemove', e => { c.style.left = e.clientX + 'px'; c.style.top = e.clientY + 'px'; });
    addEventListener('mousedown', () => c.classList.add('down')); addEventListener('mouseup', () => c.classList.remove('down'));
  });
};

const pause = ms => new Promise(r => setTimeout(r, ms));
// move the mouse like a person (in steps), then click
async function clickLike(page, locator) {
  const el = page.locator(locator).first();
  await el.scrollIntoViewIfNeeded();
  const b = await el.boundingBox();
  await page.mouse.move(b.x + b.width / 2, b.y + b.height / 2, { steps: 25 });
  await pause(350);
  await el.click();
}
async function typeLike(page, locator, text) { await clickLike(page, locator); await page.keyboard.type(text, { delay: 70 }); }
async function scrollSlow(page, px) { for (let y = 0; y < px; y += 40) { await page.mouse.wheel(0, 40); await pause(30); } }

async function part(browser, name, storageState, steps) {
  const ctx = await browser.newContext({ viewport: { width: W, height: H }, storageState,
    recordVideo: { dir: out, size: { width: W, height: H } } });
  await ctx.addInitScript(PAGE_SETUP);
  const page = await ctx.newPage();
  await steps(page, ctx);
  const state = await ctx.storageState();
  await ctx.close();   // the video is written when the context closes
  fs.renameSync(await page.video().path(), path.join(out, `intro-${name}.webm`));
  console.log('saved', `out/intro-${name}.webm`);
  return state;
}

(async () => {
  const needsLogin = PARTS.includes(2) || PARTS.includes(3);   // part 1 is public: PARTS=1 runs without a login
  if (needsLogin && (!process.env.ADMIN_EMAIL || !process.env.ADMIN_PASSWORD)) { console.error('Set ADMIN_EMAIL and ADMIN_PASSWORD (Marieke\'s demo admin).'); process.exit(1); }
  fs.mkdirSync(out, { recursive: true });
  const browser = await chromium.launch();

  // 1. The customer's side: home, courses by level, a course, pricing, the order form (not sent: no junk orders)
  if (PARTS.includes(1)) await part(browser, '1-site', undefined, async page => {
    await page.goto(BASE + '/'); await pause(1800);
    await scrollSlow(page, 700); await pause(800);
    await clickLike(page, 'nav >> text=Courses'); await page.waitForLoadState(); await pause(1200);
    await clickLike(page, 'a:has-text("Beginner")'); await page.waitForLoadState(); await pause(1200);
    await clickLike(page, '.course-grid a >> nth=0'); await page.waitForLoadState(); await pause(1500);
    await scrollSlow(page, 400); await pause(800);
    await clickLike(page, 'nav >> text=Pricing'); await page.waitForLoadState(); await pause(1500);
    await clickLike(page, 'a:has-text("Order") >> nth=0'); await page.waitForLoadState(); await pause(800);
    await typeLike(page, '#Order_Name', 'Alex Demo');
    await typeLike(page, '#Order_Email', 'alex@example.com');
    await page.selectOption('#Order_Country', 'BE'); await pause(600);
    const pay = page.locator('button:has-text("Continue to payment")');
    const b = await pay.boundingBox(); await page.mouse.move(b.x + b.width / 2, b.y + b.height / 2, { steps: 25 });
    await pause(1500);   // hover only: cut to the board here
  });

  if (!needsLogin) { await browser.close(); return; }
  // 2. Log in as Marieke (off camera), then the Office: the board refreshes itself while the agents work
  const login = await browser.newContext();
  const lp = await login.newPage();
  await lp.goto(BASE + '/Identity/Account/Login');
  await lp.fill('#Input_Email', process.env.ADMIN_EMAIL); await lp.fill('#Input_Password', process.env.ADMIN_PASSWORD);
  await lp.click('form button[type=submit]'); await lp.waitForLoadState();
  if (lp.url().includes('/Login')) { console.error('Login failed: check ADMIN_EMAIL / ADMIN_PASSWORD.'); process.exit(1); }
  const signedIn = await login.storageState(); await login.close();

  // 4. (record it before 2) The admin side: the dashboard, then the Simulation page starts fictional customers (Busy, 5 min)
  //    so the Office board moves; with REFUND=1 it also adds "A customer wants a refund" for the Approvals shot.
  if (PARTS.includes(4)) await part(browser, '4-admin-start', signedIn, async page => {
    await page.goto(BASE + '/Admin'); await pause(2500);
    await scrollSlow(page, 600); await pause(1200);
    await page.goto(BASE + '/Admin/Simulation'); await pause(1500);
    if (await page.locator('button:has-text("Start simulation")').count()) {
      await clickLike(page, 'input[name=pace][value=Busy]'); await pause(300);
      await page.selectOption('#minutes', '5'); await pause(400);
      await clickLike(page, 'button:has-text("Start simulation")'); await page.waitForLoadState(); await pause(2000);
    }
    if (process.env.REFUND === '1') { await clickLike(page, 'button:has-text("A customer wants a refund")'); await page.waitForLoadState(); await pause(1500); }
  });

  if (PARTS.includes(2)) await part(browser, `2-office${PARTS.includes(1) ? '' : '-' + Date.now()}`, signedIn, async page => {
    await page.goto(BASE + '/Admin/Office'); await pause(6000);   // "Waiting for you" and "Latest steps" first
    await page.locator('h2:has-text("The board")').first().evaluate(h => h.scrollIntoView({ behavior: 'smooth', block: 'start' }));
    const end = Date.now() + Math.max(10, OFFICE_SECONDS - 12) * 1000;
    while (Date.now() < end) {   // keep the shot alive: a small mouse drift now and then; the page refreshes itself
      await page.mouse.move(200 + Math.random() * (W - 400), 300 + Math.random() * (H - 500), { steps: 40 });
      await pause(4000);
    }
    await page.evaluate(() => scrollTo({ top: 0, behavior: 'smooth' })); await pause(5000);   // back to the latest steps
  });

  // 3. Approvals: the waiting request, and (with APPROVE=1) Marieke's click
  if (PARTS.includes(3)) await part(browser, '3-approve', signedIn, async page => {
    await page.goto(BASE + '/Admin/Approvals'); await pause(2500);
    const card = page.locator('article.card').first();
    if (await card.count()) {
      await card.scrollIntoViewIfNeeded(); await pause(2500);
      const approve = card.locator('button:has-text("Approve")');
      if (APPROVE && await approve.count()) {
        await clickLike(page, 'article.card >> nth=0 >> button:has-text("Approve")'); await page.waitForLoadState(); await pause(2500);
        // then back to the board: the case leaves "Waiting for Marieke" and the agents carry on (AFTER_SECONDS, default 20)
        await page.goto(BASE + '/Admin/Office'); await pause(1500);
        await page.locator('h2:has-text("The board")').first().evaluate(h => h.scrollIntoView({ behavior: 'smooth', block: 'start' }));
        const end = Date.now() + Number(process.env.AFTER_SECONDS || 20) * 1000;
        while (Date.now() < end) { await page.mouse.move(200 + Math.random() * (W - 400), 300 + Math.random() * (H - 500), { steps: 40 }); await pause(3000); }
      }
      else { const b = await approve.boundingBox(); if (b) await page.mouse.move(b.x + b.width / 2, b.y + b.height / 2, { steps: 25 }); await pause(2500); }
    } else { console.log('Nothing waits on Approvals: start the refund flow first (see intro-guide.md).'); await pause(2000); }
  });

  await browser.close();
})();
