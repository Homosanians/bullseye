import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { RecordedPlayer } from '../../video/recordedPlayer';
import { CasePage } from './CasePage';

/*
 * A case's clips as a line of rows or a grid of cards, each with its picture (
 * "cases has no grid like events when there are many records, and the list has no snapshot").
 */

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

function renderCase() {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now(), {}).fetch });
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <CasePage caseId="shed-break-in" />
      </AsAdmin>
    </ApiContext>,
  );
  return api;
}

const pictures = () => document.querySelectorAll<HTMLButtonElement>('[data-clip-picture]');
const clipList = () => within(screen.getByRole('region', { name: 'Clips' })).getByRole('list');

test('each clip of the list has its picture, and a click on the picture plays that clip', async () => {
  vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
  const user = userEvent.setup();
  const api = renderCase();
  await screen.findAllByRole('button', { name: /^Play the clip/ });
  const clips = (await api.getCase('shed-break-in')).clips;
  expect(pictures()).toHaveLength(clips.length);
  // The picture is the row's Play for a pointer: not a second stop for the keyboard.
  expect(pictures()[0]).toHaveAttribute('aria-hidden', 'true');

  await user.click(pictures()[1] as HTMLButtonElement);
  const second = clips[1];
  if (!second) throw new Error('the mock case has no second clip');
  const dialog = await screen.findByRole('dialog', { name: second.cameraName });
  expect(within(dialog).getByRole('slider', { name: 'Position in the clip' })).toHaveAttribute(
    'aria-valuemin',
    String(Date.parse(second.start)),
  );
});

test('the grid shows a card per clip, and the choice is kept for the next visit', async () => {
  const user = userEvent.setup();
  renderCase();
  const view = await screen.findByRole('radiogroup', { name: 'Show clips as' });
  expect(clipList()).toHaveAttribute('data-view', 'list');
  expect(clipList().querySelectorAll(':scope > li')).toHaveLength(3);
  // The list at first: each clip on the case's line.
  expect(within(view).getByRole('radio', { name: 'List' })).toBeChecked();

  await user.click(within(view).getByRole('radio', { name: 'Grid' }));
  expect(within(view).getByRole('radio', { name: 'Grid' })).toBeChecked();
  // The cards replace the line's rows: the same three clips, no dot on a line.
  expect(clipList()).toHaveAttribute('data-view', 'grid');
  expect(clipList().querySelectorAll(':scope > li')).toHaveLength(3);
  // Every card keeps its notes and its actions.
  expect(screen.getAllByRole('textbox', { name: /^Note for the clip/ })).toHaveLength(3);
  expect(screen.getAllByRole('button', { name: /^Play the clip/ })).toHaveLength(3);
  expect(window.localStorage.getItem('bullseye.cases.view')).toBe('grid');

  cleanup();
  renderCase();
  const again = await screen.findByRole('radiogroup', { name: 'Show clips as' });
  expect(within(again).getByRole('radio', { name: 'Grid' })).toBeChecked();
});

test('a phone shows the list with its pictures and no switch', async () => {
  stubViewportWidth(390);
  window.localStorage.setItem('bullseye.cases.view', 'grid');
  renderCase();
  await screen.findAllByRole('button', { name: /^Play the clip/ });
  expect(screen.queryByRole('radiogroup', { name: 'Show clips as' })).not.toBeInTheDocument();
  expect(pictures()).toHaveLength(3);
  // The grid chosen on a wider screen is not the phone's: it shows the line.
  expect(clipList()).toHaveAttribute('data-view', 'list');
});
