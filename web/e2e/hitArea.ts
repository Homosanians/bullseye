import type { Locator } from '@playwright/test';

/**
 * What a finger finds of a control, in px: the box the screen gives it, drawn or not. A control may
 * be drawn smaller than its target (a chip's remove, an (i)), which its own box does not show, and a
 * neighbour over it takes some of it away, which its own box does not show either. So the screen is
 * asked, point by point, from the control's middle outwards.
 */
export async function hitArea(control: Locator) {
  await control.evaluate((element) => {
    element.scrollIntoView({ block: 'center' });
  });
  return control.evaluate((element) => {
    const step = 0.5;
    const drawn = element.getBoundingClientRect();
    const middle = { x: drawn.x + drawn.width / 2, y: drawn.y + drawn.height / 2 };
    const reaches = (x: number, y: number) => {
      const at = document.elementFromPoint(x, y);
      return at !== null && element.contains(at);
    };
    const walk = (dx: number, dy: number) => {
      let far = 0;
      while (reaches(middle.x + dx * (far + step), middle.y + dy * (far + step))) far += step;
      return far;
    };
    const left = middle.x - walk(-1, 0);
    const right = middle.x + walk(1, 0);
    const top = middle.y - walk(0, -1);
    const bottom = middle.y + walk(0, 1);
    return {
      left,
      right,
      top,
      bottom,
      width: right - left + step,
      height: bottom - top + step,
      // A neighbour may take a corner and leave the two middle lines whole. 2 px in: a rounded
      // control has no more of its corner than that.
      corners: [left + 2, right - 2].every((x) =>
        [top + 2, bottom - 2].every((y) => reaches(x, y)),
      ),
    };
  });
}
