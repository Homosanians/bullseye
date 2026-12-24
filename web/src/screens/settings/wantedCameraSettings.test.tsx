import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { pickWanted, wantedLine } from '../../api/wantedCodecs';
import { Settings } from '../Settings';

/*
 * The wanted camera settings: ordered codec lists on Settings › Cameras and on a
 * camera's Streams tab, saved through the Save bar at either layer, empty unless set.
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
  window.location.hash = '#/settings/cameras';
});

afterEach(() => {
  window.location.hash = '';
});

vi.setConfig({ testTimeout: 15_000 });

function renderBox() {
  const calls: string[] = [];
  const box = createMockControlPlane(Date.now());
  const fetch: Fetch = (input, init) => {
    calls.push(
      `${init?.method ?? 'GET'} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim(),
    );
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { user: userEvent.setup(), calls };
}

async function add(user: ReturnType<typeof userEvent.setup>, list: string, codec: string) {
  await user.click(screen.getByRole('combobox', { name: `Add to ${list}` }));
  await user.click(screen.getByRole('option', { name: codec }));
}

test('the global lists start empty, order what is added and save in that order', async () => {
  const { user, calls } = renderBox();
  const video = await screen.findByRole('group', { name: 'Video codecs' });
  expect(video).toHaveTextContent('Leaves the camera as it is');
  expect(screen.getByRole('group', { name: 'Audio codecs' })).toHaveTextContent(
    'Leaves the camera as it is',
  );

  await add(user, 'Video codecs', 'H.265');
  await add(user, 'Video codecs', 'H.264');
  within(video).getByRole('button', { name: 'Move H.264' }).focus();
  await user.keyboard(' {ArrowUp} ');
  expect(
    within(video)
      .getAllByRole('listitem')
      .map((item) => item.textContent),
  ).toEqual(['1H.264', '2H.265']);

  await user.click(screen.getByRole('button', { name: 'Save' }));
  await vi.waitFor(() => {
    expect(
      calls.find(
        (call) =>
          call.startsWith('PATCH') && call.includes('"camera.prefer.video_codecs":["H264","H265"]'),
      ),
    ).toBeDefined();
  });
});

test("a camera's Streams tab holds its own lists, saved for the camera with the panel's bar", async () => {
  const { user, calls } = renderBox();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Yard' }));
  const panel = await screen.findByRole('complementary', { name: 'Yard' });
  await user.click(within(panel).getByRole('tab', { name: 'Streams' }));

  const audio = await within(panel).findByRole('group', { name: 'Audio codecs' });
  expect(audio).toHaveTextContent('Leaves the camera as it is');
  expect(
    (await within(panel).findAllByText('Wanted video codecs: Leaves the camera as it is.')).length,
  ).toBeGreaterThan(0);

  await user.click(within(panel).getByRole('combobox', { name: 'Add to Audio codecs' }));
  await user.click(screen.getByRole('option', { name: 'AAC' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await within(panel).findByText(/Saved for this camera/);
  expect(
    calls.find(
      (call) =>
        call.startsWith('PATCH') &&
        call.includes('/settings') &&
        call.includes('"camera.prefer.audio_codecs":["AAC"]'),
    ),
  ).toBeDefined();

  // The camera's own list is marked, and the reset goes back to the global value.
  await user.click(
    within(panel).getByRole('button', { name: /^Use the global value for Audio codecs/ }),
  );
  expect(audio).toHaveTextContent('Leaves the camera as it is');
});

test('a stream says what its wanted list comes to', () => {
  expect(wantedLine(pickWanted([], ['H264'], 'H264'))).toBe('Leaves the camera as it is');
  expect(wantedLine(pickWanted(['MJPEG'], ['H264', 'H265'], 'H264'))).toBe(
    'This camera offers none of these',
  );
  expect(wantedLine(pickWanted(['AAC', 'G711'], ['G711', 'AAC'], 'AAC'))).toBe('Applied: AAC');
  expect(wantedLine(pickWanted(['H265', 'H264'], ['H264', 'H265'], 'H264'))).toBe(
    'H.265 wanted; Refresh sets it',
  );
});
