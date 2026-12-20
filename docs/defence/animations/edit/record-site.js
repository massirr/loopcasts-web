// The customer's side for the LinkedIn video, on the LIVE site (public pages only, no login, the order is not sent):
// one sharp capture (capture.js) with the smooth pointer → clips/s1-site.mp4
const { chromium } = require('playwright');
const path = require('path'), fs = require('fs');
const C = require('./capture');
const BASE = (process.env.BASE_URL || 'https://loopcasts-koze.azurewebsites.net').replace(/\/$/, '');
const clips = path.join(__dirname, 'clips'); fs.mkdirSync(clips, { recursive: true });
const wait = ms => new Promise(r => setTimeout(r, ms));
(async () => {
  const b = await chromium.launch({ args: ['--force-device-scale-factor=2'] });
  const ctx = await b.newContext({ viewport: { width: 1080, height: 1080 }, deviceScaleFactor: 2 });
  await ctx.addInitScript(C.POINTER);
  const page = await ctx.newPage();
  await page.goto(BASE + '/'); await page.waitForLoadState('networkidle').catch(() => {}); await wait(800);
  const cap = await C.startCapture(page, path.join(clips, 'frames-site'));
  await wait(1800);                                                     // the slogan, and the order animation on the home page
  await C.glide(page, 760, 520, 900); await wait(300);
  await C.smoothScroll(page, 620, 1600); await wait(900);              // the newest courses
  await C.smoothScroll(page, 0, 1100);
  await C.clickOn(page, 'nav >> text=Courses', 1000); await page.waitForLoadState('networkidle').catch(() => {}); await wait(900);
  await C.clickOn(page, 'a:has-text("Beginner")', 900); await page.waitForLoadState('networkidle').catch(() => {}); await wait(900);
  await C.clickOn(page, '.course-grid a >> nth=0', 900); await page.waitForLoadState('networkidle').catch(() => {}); await wait(1200);
  await C.smoothScroll(page, 420, 1300); await wait(700);              // its lessons
  await C.smoothScroll(page, 0, 1100);
  await C.clickOn(page, 'nav >> text=Pricing', 1000); await page.waitForLoadState('networkidle').catch(() => {}); await wait(1500);
  await C.clickOn(page, 'a:has-text("Order") >> nth=0', 1000); await page.waitForLoadState('networkidle').catch(() => {}); await wait(600);
  await C.clickOn(page, '#Order_Name', 700); await page.keyboard.type('Alex Demo', { delay: 65 });
  await C.clickOn(page, '#Order_Email', 600); await page.keyboard.type('alex@example.com', { delay: 55 });
  await C.clickOn(page, '#Order_Country', 600); await page.selectOption('#Order_Country', 'BE'); await wait(500);
  const pay = await page.locator('button:has-text("Continue to payment")').boundingBox();
  await C.glide(page, pay.x + pay.width / 2, pay.y + pay.height / 2, 1000); await wait(1400);   // hover only: never sent
  const rec = await cap.stop(); await b.close();
  C.encode(rec, path.join(clips, 's1-site.mp4'));
  console.log('clip s1-site', (rec.t1 - rec.frames[0].t).toFixed(1) + 's');
})();
