import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from 'vitest';
import {
  DESKTOP_MIN_PX,
  PHONE_LANDSCAPE_QUERY,
  PHONE_MAX_PX,
  PHONE_QUERY,
  STACKED_QUERY,
  TABLET_MAX_PX,
  TABLET_MIN_PX,
  THUMBS_BOTTOM_MAX_PX,
  THUMBS_BOTTOM_QUERY,
  WIDE_MIN_PX,
  XWIDE_MIN_PX,
  SETTINGS_MENU_PAGE_MAX_PX,
  TOP_BAR_HEALTH_ICON_MAX_PX,
} from './breakpoints';

function styleSheets(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return styleSheets(path);
    return entry.name.endsWith('.css') && !path.endsWith('tokens.css') ? [path] : [];
  });
}

test('the desktop frame query in the style sheets follows the stacked and phone-landscape queries', () => {
  // Written out by hand in two style sheets, which cannot import the constants.
  const landscape =
    /^\(orientation: landscape\) and \(max-height: (\d+)px\) and \(pointer: coarse\)$/.exec(
      PHONE_LANDSCAPE_QUERY,
    );
  expect(landscape, 'PHONE_LANDSCAPE_QUERY changed shape: rewrite the frame query').not.toBeNull();
  const shortest = Number(landscape?.[1]) + 1;
  const sideways = `(min-width: ${String(TABLET_MIN_PX)}px) and (orientation: landscape)`;
  const frame = [
    `(min-width: ${String(DESKTOP_MIN_PX)}px)`,
    `${sideways} and (min-height: ${String(shortest)}px)`,
    `${sideways} and (pointer: fine)`,
  ].join(',\n  ');
  for (const file of ['src/screens/screens.module.css', 'src/App.module.css']) {
    const css = readFileSync(file, 'utf8');
    expect(css, `${file} lacks the desktop frame query`).toContain(`@media ${frame} {`);
  }
});

test('the three layouts are 0-599, 600-1023 and 1024 and up', () => {
  expect(PHONE_MAX_PX + 1).toBe(TABLET_MIN_PX);
  expect(TABLET_MAX_PX + 1).toBe(DESKTOP_MIN_PX);
  expect(PHONE_QUERY).toBe('(max-width: 599px)');
  expect(STACKED_QUERY).toContain('(max-width: 599px)');
});

test('the one-camera view puts the other cameras under the picture at 1300 px and below', () => {
  expect(THUMBS_BOTTOM_MAX_PX).toBe(1300);
  expect(THUMBS_BOTTOM_QUERY).toBe('(max-width: 1300px)');
  expect(THUMBS_BOTTOM_MAX_PX).toBeGreaterThan(DESKTOP_MIN_PX);
});

test('the wide classes of the live grid start at 1920 and 2560', () => {
  expect(WIDE_MIN_PX).toBe(1920);
  expect(XWIDE_MIN_PX).toBe(2560);
  expect(DESKTOP_MIN_PX).toBeLessThan(WIDE_MIN_PX);
});

test('every media query on width in the style sheets uses a breakpoint, or one of the two wide-screen exceptions', () => {
  // The Devices screen's own two widths, where its panel docks (Devices.tsx): not layouts.
  const panelWidths = new Set([1229, 1425]);
  const allowed = new Set([
    PHONE_MAX_PX,
    TABLET_MIN_PX,
    TABLET_MAX_PX,
    DESKTOP_MIN_PX,
    // The Live grid's wide classes (Task L7): TypeScript uses them; a sheet may, if a task needs it.
    WIDE_MIN_PX,
    XWIDE_MIN_PX,
    // The settings' list-then-page navigation (SettingsLayout.module.css).
    SETTINGS_MENU_PAGE_MAX_PX,
    // The top bar's health status as an icon on a narrow tablet (screens.module.css).
    TOP_BAR_HEALTH_ICON_MAX_PX,
    ...panelWidths,
  ]);
  const stray: string[] = [];
  for (const file of [
    ...styleSheets('src'),
    '../design-system/tokens.css',
    '../design-system/history/components.css',
  ]) {
    const css = readFileSync(file, 'utf8');
    for (const match of css.matchAll(/\((?:min|max)-width:\s*(\d+)px\)/g)) {
      if (!allowed.has(Number(match[1]))) stray.push(`${file}: ${match[0]}`);
    }
  }

  expect(stray, 'a width that is not a breakpoint (breakpoints.ts)').toEqual([]);
});
