import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PERMISSIONS, type CameraAudio } from '../../api/types';
import { AsAdmin, ADMIN_ME } from '../../test/asAdmin';
import { CameraAudioCard } from './CameraAudioCard';

/*
 * The camera's audio facts in its panel Overview (Phase 1e, Task 14): `gate` carries AAC at 16 kHz,
 * `porch` G.726 (recorded, as every codec the box knows), `orchard` G.711 on main and nothing on sub, and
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

function renderCard(
  deviceId: string,
  options: { override?: CameraAudio; viewer?: boolean; refreshFails?: boolean } = {},
) {
  const box = createMockControlPlane();
  const asked: string[] = [];
  const fetch: Fetch = (input, init) => {
    asked.push(input);
    if (options.refreshFails && input.endsWith('/audio/refresh')) {
      return Promise.resolve(
        new Response(JSON.stringify({ status: 503, title: 'The camera did not answer' }), {
          status: 503,
          headers: { 'content-type': 'application/problem+json' },
        }),
      );
    }
    return options.override && input.endsWith(`devices/${deviceId}/audio`)
      ? Promise.resolve(
          new Response(JSON.stringify(options.override), {
            status: 200,
            headers: { 'content-type': 'application/json' },
          }),
        )
      : box.fetch(input, init);
  };
  const client = createApiClient({ fetch });
  const tree = (id: string) => (
    <ApiContext value={client}>
      <AsAdmin me={options.viewer ? VIEWER : ADMIN_ME}>
        <CameraAudioCard deviceId={id} />
      </AsAdmin>
    </ApiContext>
  );
  const { rerender } = render(tree(deviceId));
  return {
    asked,
    switchTo: (id: string) => {
      rerender(tree(id));
    },
  };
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
  expect(within(card).getByText('G.711 A-law, 8 kHz')).toBeInTheDocument();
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

test('a g726 camera is recorded and carries no warning', async () => {
  renderCard('porch');
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('G.726, 8 kHz')).toBeInTheDocument();
  expect(within(card).queryByText(/cannot record/)).toBeNull();
});

test('a stream the box reports not recordable says its audio cannot be stored', async () => {
  const stream = {
    state: 'on' as const,
    codec: 'unsupported:G729',
    sampleRate: 8000,
    channels: 1,
    recordable: false,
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
  expect(within(card).getByText('G729, 8 kHz')).toBeInTheDocument();
  expect(
    within(card).getByText(
      'The server cannot record G729 audio, so this camera’s footage has no sound.',
    ),
  ).toBeInTheDocument();
});

test('a camera talked through its onvif backchannel says so with the codec it takes', async () => {
  renderCard('gate');
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('Talk')).toBeInTheDocument();
  expect(within(card).getByText('ONVIF backchannel, G.711 µ-law, 8 kHz')).toBeInTheDocument();
});

test('a camera talked through its maker’s audio api names the maker', async () => {
  renderCard('yard');
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('Dahua audio API, G.711 A-law, 8 kHz')).toBeInTheDocument();
});

test('a camera that cannot be talked through says not supported', async () => {
  renderCard('porch');
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('not supported')).toBeInTheDocument();
});

const GATE_UNCHECKED: CameraAudio = {
  deviceId: 'gate',
  hasInput: true,
  streams: [
    { role: 'main', state: 'on', codec: 'AAC', sampleRate: 16000, channels: 1, recordable: true },
  ],
  readAt: null,
  transcodeTarget: 'opus',
  talk: null,
};

test('a camera never checked says so and an editor checks it again', async () => {
  const { asked } = renderCard('gate', { override: GATE_UNCHECKED });
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('not checked')).toBeInTheDocument();
  await userEvent.setup().click(within(card).getByRole('button', { name: 'Check again' }));
  expect(
    await within(card).findByText('ONVIF backchannel, G.711 µ-law, 8 kHz'),
  ).toBeInTheDocument();
  expect(asked.some((path) => path.endsWith('devices/gate/audio/refresh'))).toBe(true);
});

test('a failed check on one camera is not shown on the next one opened', async () => {
  const user = userEvent.setup();
  const { switchTo } = renderCard('gate', { override: GATE_UNCHECKED, refreshFails: true });
  const card = await screen.findByRole('region', { name: 'Audio' });
  await user.click(within(card).getByRole('button', { name: 'Check again' }));
  expect(await screen.findByText(/did not answer/)).toBeInTheDocument();

  switchTo('yard');
  const next = await screen.findByRole('region', { name: 'Audio' });
  expect(await within(next).findByText('Dahua audio API, G.711 A-law, 8 kHz')).toBeInTheDocument();
  expect(screen.queryByText(/did not answer/)).toBeNull();
  expect(within(next).getByRole('button', { name: 'Check again' })).toBeEnabled();
});

test('a viewer of a camera never checked gets no check button', async () => {
  renderCard('gate', { override: GATE_UNCHECKED, viewer: true });
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('not checked')).toBeInTheDocument();
  expect(within(card).queryByRole('button', { name: 'Check again' })).toBeNull();
});

test('a camera with a speaker and no microphone still shows its talk line', async () => {
  renderCard('gate', {
    override: {
      ...GATE_UNCHECKED,
      hasInput: false,
      streams: [],
      talk: {
        supported: true,
        how: 'onvif_backchannel',
        vendorApi: null,
        codec: 'PCMU',
        sampleRate: 8000,
      },
    },
  });
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('ONVIF backchannel, G.711 µ-law, 8 kHz')).toBeInTheDocument();
  expect(within(card).queryByText('AAC, 16 kHz')).toBeNull();
});

test('a viewer sees the facts and no buttons', async () => {
  renderCard('yard', { viewer: true });
  const card = await screen.findByRole('region', { name: 'Audio' });
  expect(within(card).getByText('G.711 A-law, 8 kHz')).toBeInTheDocument();
  expect(within(card).queryAllByRole('button')).toEqual([]);
});
