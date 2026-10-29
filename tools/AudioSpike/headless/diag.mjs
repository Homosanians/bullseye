// Block 1e, Task 1: what the check page is doing after a while in one browser (for a run that seems stuck).
//   node diag.mjs <base url> <browser> <only> <seconds>
import { chromium, firefox } from 'playwright-core';

const [base, name, only, seconds] = process.argv.slice(2);
const browser = await (name === 'firefox'
  ? firefox.launch({ firefoxUserPrefs: { 'media.autoplay.default': 0, 'media.autoplay.blocking_policy': 0 } })
  : chromium.launch({ args: ['--autoplay-policy=no-user-gesture-required'] }));
const page = await browser.newPage();
page.on('console', (m) => console.log('console:', m.text().slice(0, 300)));
page.on('pageerror', (e) => console.log('page error:', e.message));
await page.goto(`${base}/check.html?auto&label=diag-${name}&only=${only}`);
await new Promise((r) => setTimeout(r, Number(seconds) * 1000));
const state = await Promise.race([
  page.evaluate(() => ({ log: document.getElementById('log').textContent.slice(-1500), t: document.getElementById('v1').currentTime, rs: document.getElementById('v1').readyState })),
  new Promise((r) => setTimeout(() => r('evaluate did not return: the page is hung'), 5000)),
]);
console.log(JSON.stringify(state, null, 1));
await browser.close();
