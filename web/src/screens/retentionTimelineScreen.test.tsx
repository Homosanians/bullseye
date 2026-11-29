import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { openSpaceSplit } from '../test/spaceSplit';
import { stubNoRoomInline, stubViewportWidth } from '../test/viewport';
import { Settings } from './Settings';

/*
 * Look C on its screens (retention grid plan, Task 7): the global Retention page and a camera's Retention panel draw
 * the timeline over the four rows; a row opens the cell's editor; the Space split's slider previews the timeline live;
 * every number reads "now of fits" with one source, the same in the rows and in the per-camera table, never "≈".
 */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/storage/retention';
});

afterEach(() => {
  vi.unstubAllGlobals();
});

function renderSettings(box: MockControlPlane = createMockControlPlane()) {
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <Routed />
    </ApiContext>,
  );
  return box;
}

const demo = () => createMockControlPlane(Date.now(), { retentionDemo: true });
const retention = () => screen.findByRole('form', { name: 'Retention' });
const timeline = (container: HTMLElement) =>
  within(container).getByRole('img', { name: /^Kept footage over time/ });
/** The timeline once the estimates are in. */
async function estimated(container: HTMLElement) {
  // Read and worked out: no lane still waiting, and no stream reported missing before the streams are read.
  await waitFor(() => {
    expect(timeline(container).getAttribute('aria-label')).not.toMatch(
      /not estimated yet|no stream/,
    );
  });
  return timeline(container);
}
const row = (container: HTMLElement, name: RegExp) =>
  within(container).getByRole('button', { name });
/** The number a row or a table cell ends with: "…, 12 of 38 d". */
const numberOf = (text: string | null) => /, ([^,]+)$/.exec(text ?? '')?.[1];

async function openGate(user: ReturnType<typeof userEvent.setup>) {
  window.location.hash = '#/settings/cameras';
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  return within(panel).findByRole('form', { name: 'Gate settings' });
}

async function perCamera(form: HTMLElement): Promise<HTMLElement> {
  const toggle = await within(form).findByRole('button', { name: 'Storage per camera' });
  if (toggle.getAttribute('aria-expanded') !== 'true') fireEvent.click(toggle);
  return within(form).findByRole('table', { name: 'Storage per camera' });
}

/** Every word on the page a person can read or hear: the text, and the names, values and tips in attributes. */
function everythingSaid(): string {
  const words = [document.body.textContent];
  for (const element of document.body.querySelectorAll('*')) {
    for (const name of ['aria-label', 'aria-valuetext', 'aria-description', 'title', 'alt']) {
      const value = element.getAttribute(name);
      if (value !== null) words.push(value);
    }
  }
  return words.join('\n');
}

test('the global Retention page draws the timeline over four rows, one per kind of footage', async () => {
  renderSettings(demo());
  const form = await retention();
  const image = await estimated(form);
  expect(image.getAttribute('aria-label')).toMatch(
    /Continuous, high quality: .+\. Continuous, low quality: .+\. Events, high quality: .+\. Events, low quality: .+\./,
  );
  const kept = within(form).getByRole('group', { name: 'Kept footage' });
  for (const name of [
    /^Continuous, high quality/,
    /^Continuous, low quality/,
    /^Events, high quality/,
    /^Events, low quality/,
  ]) {
    expect(row(kept, name)).toBeVisible();
  }
  // No outlined 2×2 grid any more: rows only.
  expect(kept).toHaveAttribute('data-layout', 'rows');
  // The split cards are gone: the timeline is the one estimate.
  expect(within(form).queryByText(/^About /)).toBeNull();
});

test('from 1024 px a row draws its rules in place where they fit', async () => {
  stubViewportWidth(1440);
  renderSettings(demo());
  const form = await retention();
  expect(within(form).getByRole('radiogroup', { name: 'Events, low quality' })).toBeInTheDocument();
  expect(within(form).queryByRole('button', { name: /^Events, low quality/ })).toBeNull();
});

test('a row opens the cell editor: a popover from 1024 px where its rules do not fit', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  renderSettings(demo());
  const form = await retention();
  await user.click(row(form, /^Continuous, low quality/));
  const dialog = screen.getByRole('dialog', { name: 'Continuous, low quality' });
  expect(dialog).toHaveAttribute('data-popover');
  expect(within(dialog).getByRole('radiogroup', { name: 'Rule' })).toBeInTheDocument();
});

test('a row opens the cell editor: a sheet below 1024 px', async () => {
  stubViewportWidth(768);
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  renderSettings(demo());
  const form = await retention();
  await user.click(row(form, /^Events, high quality/));
  const dialog = screen.getByRole('dialog', { name: 'Events, high quality' });
  expect(dialog).not.toHaveAttribute('data-popover');
  expect(within(dialog).getByRole('button', { name: 'Done' })).toBeInTheDocument();
});

test('moving the Space split slider previews the timeline from the draft', async () => {
  renderSettings(demo());
  const form = openSpaceSplit(await retention());
  const image = await estimated(form);
  const before = image.getAttribute('aria-label');
  const fits = () =>
    Number(
      form.querySelector<HTMLElement>('[data-lane="low"]')?.getAttribute('data-regular-limit'),
    );
  const low = fits();
  const handle = within(form).getByRole('slider', { name: 'HQ share' });
  for (let i = 0; i < 4; i++) fireEvent.keyDown(handle, { key: 'ArrowRight' });
  expect(handle).toHaveAttribute('aria-valuenow', '50');
  // By time, more for high quality leaves low quality a shorter history.
  expect(fits()).toBeLessThan(low);
  expect(timeline(form).getAttribute('aria-label')).not.toBe(before);
});

test('nothing on the Retention page or the camera panel says "≈"', async () => {
  const user = userEvent.setup();
  renderSettings(demo());
  const form = openSpaceSplit(await retention());
  await estimated(form);
  await within(await perCamera(form)).findByRole('cell', { name: /^Gate/ });
  expect(everythingSaid()).not.toMatch(/≈/);

  const panel = await openGate(user);
  await estimated(panel);
  openSpaceSplit(panel);
  expect(everythingSaid()).not.toMatch(/≈/);
});

test("the camera panel's timeline uses the camera's own numbers", async () => {
  const user = userEvent.setup();
  renderSettings(demo());
  const global = await estimated(await retention());
  // Gate alone caps its regular high quality at 12 h.
  expect(global.getAttribute('aria-label')).not.toMatch(/Continuous, high quality: up to 12 h/);
  const panel = await openGate(user);
  const own = await estimated(panel);
  expect(own.getAttribute('aria-label')).toMatch(/Continuous, high quality: up to 12 h/);
});

test("the camera panel's rows and the per-camera table say the same numbers", async () => {
  const user = userEvent.setup();
  renderSettings(demo());
  const form = await retention();
  const table = await perCamera(form);
  const gate = (await within(table).findByRole('cell', { name: /^Gate/ })).closest('tr');
  if (gate === null) throw new Error('no Gate row');
  const columns = within(table)
    .getAllByRole('columnheader')
    .map((header) => header.textContent.replace(/The event footage.*$/, ''));
  expect(columns).toEqual(['Camera', 'HQ', 'LQ', 'Events HQ', 'Events LQ', 'Oldest footage']);
  const cells = within(gate)
    .getAllByRole('cell')
    .map((cell) => cell.textContent);
  expect(cells[1]).toMatch(/up to 12 h$/);
  cleanup();

  renderSettings(demo());
  const panel = await openGate(user);
  await estimated(panel);
  expect(numberOf(row(panel, /^Continuous, low quality/).getAttribute('aria-label'))).toBe(
    numberOf(cells[2] ?? null),
  );
  expect(numberOf(row(panel, /^Events, high quality/).getAttribute('aria-label'))).toBe(
    numberOf(cells[3] ?? null),
  );
});

test('the page reads storage bar, Kept footage, Space split, then Storage per camera', async () => {
  renderSettings(demo());
  const form = await retention();
  const image = await estimated(form);
  const split = within(form).getByRole('button', { name: 'Space split' });
  const perCamera = await within(form).findByRole('button', { name: 'Storage per camera' });
  const before = (a: Node, b: Node) =>
    (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;
  expect(before(image, split)).toBe(true);
  expect(before(split, perCamera)).toBe(true);
});

test('the presets stand above the timeline, the rows under it', async () => {
  renderSettings(demo());
  const form = await retention();
  const image = await estimated(form);
  const presets = within(form).getByRole('radiogroup', { name: 'Preset' });
  const firstRow = within(form).getByRole('button', { name: /^Continuous, high quality/ });
  const before = (a: Node, b: Node) =>
    (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;
  expect(before(presets, image)).toBe(true);
  expect(before(image, firstRow)).toBe(true);
});

test("the global page's lanes say their reach as a range across cameras", async () => {
  renderSettings(demo());
  const form = await retention();
  await estimated(form);
  // Gate's regular high quality is capped at 12 h; the other cameras keep days.
  await waitFor(() => {
    expect(form.querySelector('[data-lane-row="high"] [data-lane-note]')?.textContent).toMatch(
      /^12 h to \d+ d$/,
    );
  });
  expect(form.querySelector('[data-lane="high"] [data-guaranteed]')).not.toBeNull();
});

test("the global page's range follows the draft: Saver caps every camera's regular HQ, so the range goes", async () => {
  const user = userEvent.setup();
  renderSettings(demo());
  const form = await retention();
  const image = await estimated(form);
  await waitFor(() => {
    expect(form.querySelector('[data-lane-row="high"] [data-lane-note]')?.textContent).toMatch(
      / to /,
    );
  });
  const before = image.getAttribute('aria-label');
  await user.click(within(form).getByRole('radio', { name: 'Saver' }));
  await waitFor(() => {
    expect(form.querySelector('[data-lane-row="high"] [data-lane-note]')?.textContent).not.toMatch(
      / to /,
    );
  });
  expect(form.querySelector('[data-lane="high"] [data-guaranteed]')).toBeNull();
  expect(timeline(form).getAttribute('aria-label')).not.toBe(before);
});
