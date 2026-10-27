import { render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets, fakeSourceClass } from '../../video/fakes';
import { twoCameras } from '../../test/twoCameras';
import { Live } from '../Live';
import { setLivePrefs } from './livePrefs';
import type { ColumnsChoice } from './layout';

/*
 * The columns All cameras draws (Task 5a): `autoColumns` of the viewport's width class, the
 * browser's choice, the cameras and the grid's own box. jsdom lays nothing out, so the window's
 * width and the grid's box are given. The mocked box has ten cameras.
 */

const innerWidth = window.innerWidth;

function lay(viewport: number, grid: number, sideways = false) {
  Object.defineProperty(window, 'innerWidth', { configurable: true, value: viewport });
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.tagName === 'UL' ? grid : 0;
  });
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches:
      (sideways && query.includes('max-height: 500px')) ||
      (viewport < 600 && query.includes('max-width: 599px')),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

async function columnsWith(choice: ColumnsChoice, two = false) {
  setLivePrefs({ columns: choice });
  const view = render(
    <ApiContext
      value={createApiClient({
        fetch: two ? twoCameras(createMockControlPlane().fetch) : createMockControlPlane().fetch,
      })}
    >
      <LiveSocketContext value={fakeSockets().create}>
        <Live />
      </LiveSocketContext>
    </ApiContext>,
  );
  const grid = await screen.findByRole('list', { name: 'Cameras' });
  await waitFor(() => {
    expect(grid.children.length).toBe(two ? 2 : 10);
  });
  const columns = grid.style.getPropertyValue('--live-columns');
  view.unmount();
  return Number(columns);
}

beforeEach(() => {
  window.location.hash = '#/live';
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
});

afterEach(() => {
  setLivePrefs({ columns: 'auto' });
  Object.defineProperty(window, 'innerWidth', { configurable: true, value: innerWidth });
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

test('all cameras draws the auto columns of the width class and never more than the cameras', async () => {
  lay(390, 358);
  expect(await columnsWith('auto')).toBe(1);
  lay(800, 760);
  expect(await columnsWith('auto')).toBe(2);
  lay(1440, 1100);
  expect(await columnsWith('auto')).toBe(3);
  lay(2560, 2200);
  expect(await columnsWith('auto')).toBe(5);
  // Two cameras draw two, whatever the class.
  expect(await columnsWith('auto', true)).toBe(2);
});

test('a chosen number of columns is drawn and capped by the minimum tile of the grid box', async () => {
  lay(1440, 1100);
  expect(await columnsWith(2)).toBe(2);
  // 420 px of grid holds two tiles of 200 px with the 8 px gap, not three.
  lay(1440, 420);
  expect(await columnsWith(3)).toBe(2);
  // Six chosen: six fit; two cameras draw two.
  lay(1440, 1400);
  expect(await columnsWith(6)).toBe(6);
  expect(await columnsWith(6, true)).toBe(2);
});

test('a phone held sideways shows two columns on auto', async () => {
  lay(844, 800, true);
  expect(await columnsWith('auto')).toBe(2);
  // Upright, one.
  lay(390, 358);
  expect(await columnsWith('auto')).toBe(1);
});
