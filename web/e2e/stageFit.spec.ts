import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

// Giving the app's videos a stream of their own makes the app's media source go away under it,
// which it logs. That is this test's doing, not a fault it looks for: only that message is allowed.
test.use({ allowedErrors: [/SourceBuffer.*removed from the parent media source/] });

/*
 * The one-camera view's picture stays inside the stage (Task 61). The mocked box has no picture,
 * so the layers are given real ones: each video gets a live MediaStream drawn on a canvas of a
 * real camera's size (a 16:9 main of 2560 x 1440, a 4:3 sub of 640 x 480), and the held-frame
 * canvases are sized the way holdFrame sizes them (to the video they copied). The browser then
 * lays them out with those intrinsic sizes, which is what the earlier, size-less tests never did.
 */

const SIZES = [
  { width: 2560, height: 1440 },
  { width: 1920, height: 1080 },
  { width: 1280, height: 800 },
  { width: 390, height: 844 },
] as const;

const MAIN = { width: 2560, height: 1440 };
const SUB = { width: 640, height: 480 };

interface Layer {
  tag: string;
  cls: string;
  box: { left: number; top: number; right: number; bottom: number };
  fitted: { left: number; top: number; right: number; bottom: number };
}

/** Gives every picture layer a real intrinsic size and reports where each one is drawn. */
async function giveSizes(page: Page, sizes: { video: number[][]; hold: number[] }) {
  await page.evaluate(async ({ video, hold }) => {
    const videos = [
      ...document.querySelectorAll<HTMLVideoElement>(
        'figure[data-device="gate"][data-mode] [class*="tileZoom"] video',
      ),
    ];
    await Promise.all(
      videos.map(async (element, index) => {
        const [w = 640, h = 480] = video[index] ?? [640, 480];
        const canvas = document.createElement('canvas');
        canvas.width = w;
        canvas.height = h;
        const context = canvas.getContext('2d');
        const draw = () => {
          if (!context) return;
          context.fillStyle = '#336';
          context.fillRect(0, 0, w, h);
          context.fillStyle = '#fff';
          context.font = `${String(Math.round(h / 10))}px sans-serif`;
          context.fillText(`${String(w)}x${String(h)} 12:00:00`, w / 20, h / 2);
        };
        draw();
        element.srcObject = canvas.captureStream(10);
        setInterval(draw, 100);
        await element.play().catch(() => undefined);
        await new Promise<void>((resolve) => {
          if (element.videoWidth > 0) resolve();
          else
            element.addEventListener(
              'loadedmetadata',
              () => {
                resolve();
              },
              { once: true },
            );
        });
      }),
    );
    for (const canvas of document.querySelectorAll<HTMLCanvasElement>(
      'figure[data-device="gate"][data-mode] [class*="stageHold"]',
    )) {
      canvas.width = hold[0] ?? 640;
      canvas.height = hold[1] ?? 480;
    }
  }, sizes);
}

async function layers(page: Page): Promise<{ picture: Layer['box']; layers: Layer[] }> {
  return page.evaluate(() => {
    const picture = document
      .querySelector('figure[data-device="gate"][data-mode] [class*="tilePicture"]')
      ?.getBoundingClientRect() as DOMRect;
    const found: Layer[] = [];
    for (const element of document.querySelectorAll<HTMLElement>(
      'figure[data-device="gate"][data-mode] [class*="tileZoom"] video, figure[data-device="gate"][data-mode] [class*="tileZoom"] canvas',
    )) {
      const style = getComputedStyle(element);
      if (style.display === 'none' || style.visibility === 'hidden' || style.opacity === '0') {
        continue;
      }
      // A held-frame canvas that is not holding is display:none; a visible one is checked.
      const rect = element.getBoundingClientRect();
      const intrinsic =
        element instanceof HTMLVideoElement
          ? { w: element.videoWidth, h: element.videoHeight }
          : { w: (element as HTMLCanvasElement).width, h: (element as HTMLCanvasElement).height };
      const scale =
        intrinsic.w > 0 && intrinsic.h > 0
          ? Math.min(rect.width / intrinsic.w, rect.height / intrinsic.h)
          : 0;
      if (scale === 0) {
        found.push({
          tag: element.tagName,
          cls: element.className,
          box: { left: rect.left, top: rect.top, right: rect.right, bottom: rect.bottom },
          fitted: { left: rect.left, top: rect.top, right: rect.right, bottom: rect.bottom },
        });
        continue;
      }
      const w = intrinsic.w * scale;
      const h = intrinsic.h * scale;
      const left = rect.left + (rect.width - w) / 2;
      const top = rect.top + (rect.height - h) / 2;
      found.push({
        tag: element.tagName,
        cls: element.className,
        box: { left: rect.left, top: rect.top, right: rect.right, bottom: rect.bottom },
        fitted: { left, top, right: left + w, bottom: top + h },
      });
    }
    return {
      picture: {
        left: picture.left,
        top: picture.top,
        right: picture.right,
        bottom: picture.bottom,
      },
      layers: found,
    };
  });
}

async function check(page: Page, label: string) {
  const { picture, layers: found } = await layers(page);
  expect(found.length, `${label}: layers drawn`).toBeGreaterThan(0);
  for (const layer of found) {
    const where = `${label}: ${layer.tag}.${layer.cls} ${JSON.stringify(layer)}`;
    expect(layer.box.left, `${where} left`).toBeGreaterThanOrEqual(picture.left - 1);
    expect(layer.box.right, `${where} right`).toBeLessThanOrEqual(picture.right + 1);
    expect(layer.box.top, `${where} top`).toBeGreaterThanOrEqual(picture.top - 1);
    expect(layer.box.bottom, `${where} bottom`).toBeLessThanOrEqual(picture.bottom + 1);
    expect(layer.fitted.left, `${where} picture left`).toBeGreaterThanOrEqual(picture.left - 1);
    expect(layer.fitted.right, `${where} picture right`).toBeLessThanOrEqual(picture.right + 1);
  }
  const page_ = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth,
  }));
  expect(page_.scrollWidth, `${label}: page scrolls sideways`).toBeLessThanOrEqual(
    page_.innerWidth,
  );
  // The stage itself is inside the window.
  const stage = await page.locator('figure[data-device="gate"][data-mode]').boundingBox();
  const view = page.viewportSize();
  expect((stage?.x ?? 0) + (stage?.width ?? 0)).toBeLessThanOrEqual((view?.width ?? 0) + 1);
}

for (const size of SIZES) {
  test(`the picture stays inside the stage at ${String(size.width)} x ${String(size.height)}, in Live and Playback`, async ({
    page,
  }) => {
    await page.setViewportSize(size);
    await page.goto('./#/live/gate');
    const stage = page.locator('figure[data-mode="live"]');
    await expect(stage).toBeVisible();
    // Live: the main stream in front, the sub stream just left behind it, a held frame of the sub.
    await giveSizes(page, {
      video: [
        [MAIN.width, MAIN.height],
        [SUB.width, SUB.height],
        [MAIN.width, MAIN.height],
      ],
      hold: [SUB.width, SUB.height],
    });
    await check(page, 'live');

    await page.goto(`./#/live/gate?at=${String(Date.now() - 3_600_000)}`);
    await expect(page.locator('figure[data-device="gate"][data-mode="playback"]')).toBeVisible();
    await giveSizes(page, {
      video: [
        [SUB.width, SUB.height],
        [MAIN.width, MAIN.height],
        [MAIN.width, MAIN.height],
      ],
      hold: [SUB.width, SUB.height],
    });
    await check(page, 'playback');
  });
}
