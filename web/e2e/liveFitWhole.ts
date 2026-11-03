import type { Page } from '@playwright/test';
import { expect } from './fixtures';

/*
 * "Fit whole tiles", shared by the desktop and phone specs: the option on for
 * this browser, and the check that no tile of the grid is cut by the edge of what shows it.
 */

/** Opens Live with `cameras` cameras and the option on (and Columns, where given). */
export async function openFitted(page: Page, cameras: number, columns?: number): Promise<void> {
  await page.addInitScript((chosen) => {
    window.localStorage.setItem('bullseye.liveFitWhole', '1');
    if (chosen !== null) window.localStorage.setItem('bullseye.liveColumns', String(chosen));
  }, columns ?? null);
  await page.goto(`./?cameras=${String(cameras)}#/live`);
  await expect(page.getByRole('list', { name: 'Cameras' })).toHaveAttribute('data-fit', '');
}

/**
 * Every tile shown lies wholly inside what shows it: the window, the box that scrolls the grid
 * and, on a phone, above the bottom bar. Nothing scrolls the grid out of sight either. Returns
 * the number of tiles shown.
 */
export async function wholeTilesShown(page: Page): Promise<number> {
  return page.getByRole('list', { name: 'Cameras' }).evaluate((list) => {
    let scroller: Element | null = null;
    for (let at = list.parentElement; at !== null; at = at.parentElement) {
      const { overflowY } = getComputedStyle(at);
      if (overflowY === 'auto' || overflowY === 'scroll') {
        scroller = at;
        break;
      }
    }
    const frame = scroller?.getBoundingClientRect() ?? new DOMRect(0, 0, innerWidth, innerHeight);
    let bottom = Math.min(innerHeight, frame.bottom);
    let top = Math.max(0, frame.top);
    // A bar fixed over the page (the phone's bottom bar, the top bar) covers what lies under it.
    for (const bar of document.querySelectorAll('nav, header')) {
      if (getComputedStyle(bar).position !== 'fixed') continue;
      const box = bar.getBoundingClientRect();
      if (box.height === 0) continue;
      if (box.top > innerHeight / 2) bottom = Math.min(bottom, box.top);
      else top = Math.max(top, box.bottom);
    }
    const tiles = [...list.querySelectorAll('figure')];
    for (const tile of tiles) {
      const box = tile.getBoundingClientRect();
      if (
        box.top < top - 1 ||
        box.bottom > bottom + 1 ||
        box.left < -1 ||
        box.right > innerWidth + 1
      ) {
        throw new Error(
          `a tile is cut: ${JSON.stringify({ top: box.top, bottom: box.bottom, from: top, to: bottom })}`,
        );
      }
    }
    if (scroller !== null && scroller.scrollHeight > scroller.clientHeight + 1) {
      const grid = list.getBoundingClientRect();
      if (grid.bottom > bottom + 1) throw new Error('the grid scrolls out of sight');
    }
    return tiles.length;
  });
}
