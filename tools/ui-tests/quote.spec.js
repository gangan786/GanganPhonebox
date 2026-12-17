const { test, expect } = require('@playwright/test');

const config = (options) => JSON.stringify({
  night: { enabled: false }, rules: [], shortcuts: [],
  pages: [{ id: 'quotes', title: 'Home', widgets: [
    { id: 'q', type: 'quote', x: 0, y: 0, w: 6, h: 4, options },
  ] }],
});

async function open(page, options, cache) {
  await page.addInitScript(([cfg, hitokoto]) => {
    localStorage.setItem('cfg', cfg);
    localStorage.setItem('pb-demo-config', cfg);
    if (hitokoto) localStorage.setItem('nc:hitokoto', JSON.stringify(hitokoto));
    else localStorage.removeItem('nc:hitokoto');
  }, [config(options), cache]);
  await page.goto('/panel/');
}

test('an empty quote widget asks Hitokoto and a tap asks again', async ({ page }) => {
  let calls = 0;
  await page.route('https://v1.hitokoto.cn/**', async (route) => {
    calls++;
    await route.fulfill({
      json: calls === 1
        ? { uuid: 'first', hitokoto: '第一条一言', from: '出处甲', from_who: '作者甲' }
        : { uuid: 'second', hitokoto: '第二条一言', from: '出处乙', from_who: null },
    });
  });
  await open(page, { minutes: 30, quotes: [] });
  const box = page.locator('[data-wid="q"]');
  await expect(box.locator('.qt-q')).toHaveText('第一条一言');
  await expect(box.locator('.qt-a')).toHaveText('— 作者甲');
  expect(calls).toBe(1);

  await box.click();
  await expect(box.locator('.qt-q')).toHaveText('第二条一言');
  await expect(box.locator('.qt-a')).toHaveText('— 出处乙');
  expect(calls).toBe(2);
});

test('it asks Hitokoto again after the Change every period', async ({ page }) => {
  await page.clock.install({ time: new Date('2026-12-18T00:00:00Z') });
  let calls = 0;
  await page.route('https://v1.hitokoto.cn/**', async (route) => {
    calls++;
    await route.fulfill({ json: { uuid: 'u' + calls, hitokoto: '轮换' + calls, from: '出处', from_who: '作者' } });
  });
  await open(page, { minutes: 1, quotes: [] });
  const box = page.locator('[data-wid="q"]');
  await expect(box.locator('.qt-q')).toHaveText('轮换1');
  await page.clock.runFor(60_000);
  await expect(box.locator('.qt-q')).toHaveText('轮换2');
});

test('quotes of one\'s own replace Hitokoto and never fetch it', async ({ page }) => {
  let calls = 0;
  await page.route('https://v1.hitokoto.cn/**', async (route) => { calls++; await route.abort(); });
  await open(page, { minutes: 30, quotes: ['自定义一句 — 作者甲', '自定义二句 — 作者乙'] });
  const box = page.locator('[data-wid="q"]');
  await expect(box.locator('.qt-q')).toHaveText(/^自定义[一二]句$/);
  await expect(box.locator('.qt-a')).toHaveText(/^— 作者[甲乙]$/);
  await page.waitForTimeout(200);
  expect(calls).toBe(0);
});

test('the last Hitokoto answer stays while the API is down', async ({ page }) => {
  await page.route('https://v1.hitokoto.cn/**', async (route) => {
    await route.fulfill({ status: 503, body: 'offline' });
  });
  await open(page, { minutes: 30, quotes: [] }, {
    id: 'cached', text: '上次拿到的一言', author: '作者丙', at: Date.now() - 2 * 60 * 60_000,
  });
  const box = page.locator('[data-wid="q"]');
  await expect(box.locator('.qt-q')).toHaveText('上次拿到的一言');
  await expect(box.locator('.qt-a')).toHaveText('— 作者丙');
});

test('without a cache it falls back to a built-in quote when the API is down', async ({ page }) => {
  await page.route('https://v1.hitokoto.cn/**', async (route) => {
    await route.fulfill({ status: 503, body: 'offline' });
  });
  await open(page, { minutes: 30, quotes: [] });
  const box = page.locator('[data-wid="q"]');
  await expect(box.locator('.qt-q')).not.toBeEmpty();
  await expect(box.locator('.qt-a')).toContainText('— ');
});
