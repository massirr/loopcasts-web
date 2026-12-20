// Sharp stills for the LinkedIn edit (2x pixels), plus where things are on them (boxes.json): the edit page zooms
// into these instead of into a 1080 screen recording. Same privacy mask idea as record-tour.js.
//   BASE_URL=http://localhost:5180 ADMIN_EMAIL=… ADMIN_PASSWORD=… CASE=C-5 node shots.js
// Before running: a case that waits for Marieke with a pending "Refund an order" request (see ../intro-guide.md).
const { chromium } = require('playwright');
const fs = require('fs'), path = require('path');
const BASE = (process.env.BASE_URL || 'https://loopcasts-koze.azurewebsites.net').replace(/\/$/, '');
const CASE = process.env.CASE || 'C-5';
const out = path.join(__dirname, 'shots'); fs.mkdirSync(out, { recursive: true });
const boxes = {};
const MASK = () => addEventListener('DOMContentLoaded', () => {
  const SAFE = /@(example\.(com|org|net)|loopcasts\.example)$/i, EMAIL = /[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}/gi;
  const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  for (let n; (n = w.nextNode());) n.nodeValue = n.nodeValue.replace(EMAIL, m => SAFE.test(m) ? m : 'customer@example.com');
  const s = document.createElement('style'); s.textContent = '.menu-who,.nav .chip,[data-private]{filter:blur(6px)!important}'; document.head.appendChild(s);
});
const box = async (page, loc) => { const b = await loc.first().boundingBox(); return b && { x: b.x, y: b.y, w: b.width, h: b.height }; };
async function shot(ctx, name, url, prep) {
  const page = await ctx.newPage(); await page.goto(BASE + url); await page.waitForLoadState('networkidle').catch(() => {});
  boxes[name] = (await prep?.(page)) || {}; await page.waitForTimeout(400);
  await page.screenshot({ path: path.join(out, name + '.png') }); await page.close(); console.log('shot', name);
}
// the smallest element on the board whose text starts with the case reference
const caseCard = page => page.locator('.office-board :text-matches("^' + CASE + '\\\\b")');

(async () => {
  const browser = await chromium.launch();
  const opts = { viewport: { width: 1080, height: 1080 }, deviceScaleFactor: 2 };
  const pub = await browser.newContext(opts); await pub.addInitScript(MASK);
  await shot(pub, 'home', '/');
  await shot(pub, 'order', '/Pricing', async page => {
    await page.locator('a:has-text("Order")').first().click(); await page.waitForLoadState();
    await page.fill('#Order_Name', 'Alex Demo'); await page.fill('#Order_Email', 'alex@example.com');
    await page.selectOption('#Order_Country', 'BE'); await page.locator('h1').first().scrollIntoViewIfNeeded();
    await page.evaluate(() => scrollTo(0, 0));
    return { form: await box(page, page.locator('form.form')), summary: await box(page, page.locator('aside.summary')),
      pay: await box(page, page.locator('button:has-text("Continue to payment")')) };
  });
  // log in once, off camera
  const adm = await browser.newContext(opts); await adm.addInitScript(MASK);
  const lp = await adm.newPage(); await lp.goto(BASE + '/Identity/Account/Login');
  await lp.fill('#Input_Email', process.env.ADMIN_EMAIL); await lp.fill('#Input_Password', process.env.ADMIN_PASSWORD);
  await lp.click('form button[type=submit]'); await lp.waitForLoadState(); await lp.close();
  const board = async page => {
    await page.locator('#board-title').evaluate(h => h.scrollIntoView({ block: 'start' })); await page.waitForTimeout(800);
    return { board: await box(page, page.locator('.office-board')), card: await box(page, caseCard(page)) };
  };
  await shot(adm, 'board-before', '/Admin/Office', board);
  // the request card, before and after the click (the click is real: the refund is approved)
  const page = await adm.newPage(); await page.goto(BASE + '/Admin/Approvals'); await page.waitForLoadState();
  const card = page.locator('article.card').filter({ hasText: 'Refund' }).first();
  await card.scrollIntoViewIfNeeded(); await page.waitForTimeout(300);
  boxes['approve'] = { card: await box(page, card), button: await box(page, card.locator('button:has-text("Approve")')) };
  await page.screenshot({ path: path.join(out, 'approve.png') }); console.log('shot approve');
  if (process.env.APPROVE === '1') {
    await card.locator('button:has-text("Approve")').click(); await page.waitForLoadState(); await page.waitForTimeout(600);
    const flash = page.locator('.flash, .alert, [role=status]').first();
    boxes['approved'] = { flash: await box(page, flash) };
    await page.screenshot({ path: path.join(out, 'approved.png') }); console.log('shot approved');
    await shot(adm, 'board-after', '/Admin/Office', board);
  }
  fs.writeFileSync(path.join(out, 'boxes.json'), JSON.stringify(boxes, null, 1));
  await browser.close();
})();
