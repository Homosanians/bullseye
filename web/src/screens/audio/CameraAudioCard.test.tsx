import { render, screen, waitFor, within } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PERMISSIONS, type CameraAudio } from '../../api/types';
import { AsAdmin, ADMIN_ME } from '../../test/asAdmin';
import { CameraAudioCard } from './CameraAudioCard';

/*
 * The camera's audio facts in its panel Overview (Phase 1e, Task 14): `gate` carries AAC at 16 kHz,
 * `porch` G.726 that the box reports not recordable, `orchard` G.711 on main and nothing on sub, and
 * `dune` has no audio input.
 */

const VIEWER = {
  ...ADMIN_ME,
  id: 'ann',
  name: 'Ann',
  isAdmin: false,
  level: 'viewOnly' as const,
  permissions: PERMISSIONS.filter((one) => one !== 'editDeviceSettings'),
};

function renderCard(deviceId: string, options: { override?: CameraAudio; viewer?: boolean } = {}) {
  const box = createMockControlPlane();
  const asked: string[] = [];
  const fetch: Fetch = (input, init) => {
    asked.push(input);
    return options.override && input.endsWith(`devices/${deviceId}/audio`)
      ? Promise.resolve(
          new Response(JSON.stringify(options.override), {
            status: 200,
            headers: { 'content-type': 'application/json' },
          }),
        )
      : box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin me={options.viewer ? VIEWER : ADMIN_ME}>
        <CameraAudioCard deviceId={deviceId} />
      </AsAdmin>
    </ApiContext>,
  );
  return { asked };
}

test('a camera carrying aac says its codec and rate', async () => {
  renderCard('gate');
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('AAC, 16 kHz')).toBeInTheDocument();
  // Both streams carry the same: one line.
  expect(within(card).queryByText('Sub stream audio')).toBeNull();
});

test('a stream that carries no audio says none', async () => {
  renderCard('orchard');
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('G.711, 8 kHz')).toBeInTheDocument();
  expect(within(card).getByText('Sub stream audio')).toBeInTheDocument();
  expect(within(card).getByText('none')).toBeInTheDocument();
});

test('a camera with no audio input shows no audio card', async () => {
  const { asked } = renderCard('dune');
  await waitFor(() => {
    expect(asked.some((path) => path.endsWith('devices/dune/audio'))).toBe(true);
  });
  // Let the answer land.
  await new Promise((resolve) => setTimeout(resolve, 0));
  expect(screen.queryByRole('region', { name: 'Audio' })).toBeNull();
});

test('a g726 camera says its audio cannot be stored only when the box reports it not recordable', async () => {
  renderCard('porch');
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('G.726, 8 kHz')).toBeInTheDocument();
  expect(
    within(card).getByText(
      'The server cannot record G.726 audio, so this camera’s footage has no sound.',
    ),
  ).toBeInTheDocument();
});

test('a g726 stream the box reports recordable carries no warning', async () => {
  const stream = {
    state: 'on' as const,
    codec: 'G726',
    sampleRate: 8000,
    channels: 1,
    recordable: true,
  };
  renderCard('porch', {
    override: {
      deviceId: 'porch',
      hasInput: true,
      streams: [
        { role: 'main', ...stream },
        { role: 'sub', ...stream },
      ],
      readAt: null,
      transcodeTarget: 'opus',
      talk: null,
    },
  });
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('G.726, 8 kHz')).toBeInTheDocument();
  expect(within(card).queryByText(/cannot record/)).toBeNull();
});

test('a viewer sees the facts and no buttons', async () => {
  renderCard('yard', { viewer: true });
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('G.711, 8 kHz')).toBeInTheDocument();
  expect(within(card).queryAllByRole('button')).toEqual([]);
});
