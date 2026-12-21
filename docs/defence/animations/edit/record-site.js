// The customer's side for the LinkedIn video, on the LIVE site (public pages only, no login, the order is not sent):
// home page and a question to the chat assistant (hermes-vm on), courses, a course, pricing, the order form.
// One sharp capture (capture.js) with the smooth pointer → clips/s1-site.mp4
const { chromium } = require('playwright');
const path = require('path'), fs = require('fs');
const C = require('./capture');
const BASE = (process.env.BASE_URL || 'https://loopcasts-koze.azurewebsites.net').replace(/\/$/, '');
const clips = path.join(__dirname, 'clips'); fs.mkdirSync(clips, { recursive: true });
const wait = ms => new Promise(r => setTimeout(r, ms));
(async () => {
  const b = await chromium.launch(C.LAUNCH);
  const ctx = await b.newContext({ viewport: { width: 1080, height: 1080 }, deviceScaleFactor: 2 });
  await ctx.addInitScript(C.POINTER);
  const page = await ctx.newPage();
  await page.goto(BASE + '/'); await page.waitForLoadState('networkidle').catch(() => {}); await wait(800);
  const cap = await C.startCapture(page, path.join(clips, 'frames-site'));
  await wait(1800);                                                     // the slogan, and the order animation on the home page
  // on the home page, the chat assistant (n8n + an AI model, on hermes-vm): a real question, a real answer; its
  // "Thinking…" wait is sped up. A plans question: a course question makes the assistant fetch all 57 courses, and that
  // answer is over Groq's free 8 000 tokens/minute (21/12: "isn't available").
  await C.clickOn(page, '.chat-window-toggle', 900); await wait(900);
  await C.clickOn(page, '.chat-inputs textarea', 600);
  await page.keyboard.type("We're a team of 5. Which plan fits us?", { delay: 45 }); await wait(400);
  const bots = await page.locator('.chat-message-from-bot').count();
  await C.clickOn(page, '.chat-input-send-button', 500);
  const asked = Date.now() / 1000;
  await page.waitForFunction(n => document.querySelectorAll('.chat-message-from-bot').length > n && !document.querySelector('.chat-message-typing'), bots, { timeout: 90000 });
  const answered = Date.now() / 1000, answer = await page.locator('.chat-message-from-bot').last().textContent();
  console.log('chat:', answer.slice(0, 160));
  if (/isn't available|couldn't answer/i.test(answer)) throw new Error('the chat did not answer: is hermes-vm on (n8n)?');
  await page.evaluate(() => [...document.querySelectorAll('.chat-message-from-bot')].at(-1)
    .scrollIntoView({ block: 'start', behavior: 'smooth' }));        // the start of the answer, not its end
  await wait(5500);                                                    // read it
  await C.clickOn(page, '.chat-window-toggle', 900); await wait(600);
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
  await C.clickOn(page, '#Order_Name', 700); await page.keyboard.type('John Doe', { delay: 65 });
  await C.clickOn(page, '#Order_Email', 600); await page.keyboard.type('john.doe@example.com', { delay: 55 });
  await C.clickOn(page, '#Order_Country', 600); await page.selectOption('#Order_Country', 'BE'); await wait(500);
  const pay = await page.locator('button:has-text("Continue to payment")').boundingBox();
  await C.glide(page, pay.x + pay.width / 2, pay.y + pay.height / 2, 1000); await wait(1400);   // hover only: never sent
  const rec = await cap.stop(); await b.close();
  const t0 = rec.frames[0].t, think = (answered - asked - 0.5) / 1.2;   // the wait for the answer: about 1.2 s on screen
  C.encode(rec, path.join(clips, 's1-site.mp4'), { speed: x => x >= asked - t0 + 0.5 && x < answered - t0 ? Math.max(1, think) : 1 });
  console.log('clip s1-site', (rec.t1 - rec.frames[0].t).toFixed(1) + 's');
})();
