import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PERMISSIONS, type StreamRole } from '../../api/types';
import { AsAdmin, ADMIN_ME } from '../../test/asAdmin';
import { chooseOption } from '../../test/chooseOption';
import { AAC_RECOMMENDED, AudioEncoderCard } from './AudioEncoderCard';

/*
 * A stream's audio encoder card, on the mock: `yard` holds G.711 and offers AAC,
 * `gate` holds AAC, `orchard` keeps G.711 whatever is asked and its sub stream is off, `gantry` is off
 * and cannot be turned on, and `dune` has no audio input.
 */

interface Call {
  method: string;
  path: string;
  body: string | null;
}

const VIEWER = {
  ...ADMIN_ME,
  id: 'ann',
  name: 'Ann',
  isAdmin: false,
  level: 'viewOnly' as const,
  permissions: PERMISSIONS.filter((one) => one !== 'editDeviceSettings'),
};

function renderCard(deviceId: string, role: StreamRole = 'main', viewer = false) {
  const box = createMockControlPlane();
  const calls: Call[] = [];
  const fetch: Fetch = (input, init) => {
    calls.push({
      method: init?.method ?? 'GET',
      path: input.replace(/^api\/v1\//, ''),
      body: typeof init?.body === 'string' ? init.body : null,
    });
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin me={viewer ? VIEWER : ADMIN_ME}>
        <AudioEncoderCard deviceId={deviceId} role={role} />
      </AsAdmin>
    </ApiContext>,
  );
  return { calls, user: userEvent.setup() };
}

/** The card once the camera answered: a first read is a skeleton, so wait for its body. */
async function loaded(name: string): Promise<HTMLElement> {
  await waitFor(() => {
    const card = screen.getByRole('region', { name });
    expect(card.querySelector('[role="combobox"], [role="alert"], p')).not.toBeNull();
  });
  return screen.getByRole('region', { name });
}

const puts = (calls: Call[]) => calls.filter((call) => call.method === 'PUT');

test('a g711 stream offering aac shows the recommendation and one click switches it', async () => {
  const { calls, user } = renderCard('yard');
  const card = await loaded('Main stream audio');
  expect(
    within(card).getByRole('combobox', { name: 'Main stream audio encoding' }),
  ).toHaveTextContent('G.711');
  // The recommendation is the button's (i), not text on the card.
  expect(
    within(card).getByRole('button', { name: 'More about Switch to AAC' }),
  ).toHaveAccessibleDescription(AAC_RECOMMENDED);
  expect(within(card).queryByText(AAC_RECOMMENDED, { selector: 'p' })).toBeNull();

  await user.click(within(card).getByRole('button', { name: 'Switch to AAC' }));

  expect(
    await within(card).findByText('Applied. The camera holds the new settings.'),
  ).toBeInTheDocument();
  expect(puts(calls).map((call) => [call.path, call.body])).toEqual([
    ['devices/yard/streams/main/audio-encoder', '{"encoding":"AAC"}'],
  ]);
  expect(
    within(card).getByRole('combobox', { name: 'Main stream audio encoding' }),
  ).toHaveTextContent('AAC');
  expect(within(card).queryByRole('button', { name: 'Switch to AAC' })).toBeNull();
});

test('an aac stream shows no recommendation', async () => {
  renderCard('gate');
  const card = await loaded('Main stream audio');
  expect(
    within(card).getByRole('combobox', { name: 'Main stream audio encoding' }),
  ).toHaveTextContent('AAC');
  expect(within(card).queryByRole('button', { name: 'Switch to AAC' })).toBeNull();
  expect(within(card).queryByRole('button', { name: 'More about Switch to AAC' })).toBeNull();
});

test('a refused switch shows what the camera kept', async () => {
  const { user } = renderCard('orchard');
  const card = await loaded('Main stream audio');
  await user.click(within(card).getByRole('button', { name: 'Switch to AAC' }));

  expect(
    await within(card).findByText('The camera holds G.711 for the encoding, not AAC.'),
  ).toBeInTheDocument();
  expect(
    within(card).getByText(
      'Applied. The camera did not take everything as asked; what it holds is shown.',
    ),
  ).toBeInTheDocument();
  expect(
    within(card).getByRole('combobox', { name: 'Main stream audio encoding' }),
  ).toHaveTextContent('G.711');
});

test('the notes of what the camera kept go with the next edit and with revert', async () => {
  const { user } = renderCard('orchard');
  const card = await loaded('Main stream audio');
  const kept = 'The camera holds G.711 for the encoding, not AAC.';
  const applied = 'Applied. The camera did not take everything as asked; what it holds is shown.';

  await user.click(within(card).getByRole('button', { name: 'Switch to AAC' }));
  expect(await within(card).findByText(kept)).toBeInTheDocument();
  await chooseOption('Main stream audio encoding', 'AAC', user);
  expect(within(card).queryByText(kept)).toBeNull();
  expect(within(card).queryByText(applied)).toBeNull();

  // Revert goes back to what the camera holds, and the old answer does not come back.
  await user.click(within(card).getByRole('button', { name: 'Revert' }));
  expect(
    within(card).getByRole('combobox', { name: 'Main stream audio encoding' }),
  ).toHaveTextContent('G.711');
  expect(within(card).queryByText(kept)).toBeNull();
  expect(within(card).queryByText(applied)).toBeNull();
});

test('the server saying aac is not recommended hides switch to aac though the camera offers it', async () => {
  const box = createMockControlPlane();
  const fetch: Fetch = async (input, init) => {
    const answer = await box.fetch(input, init);
    if (!input.endsWith('devices/yard/streams/main/audio-encoder') || init?.method === 'PUT') {
      return answer;
    }
    const encoder = { ...((await answer.json()) as object), recommendAac: false };
    return new Response(JSON.stringify(encoder), {
      status: 200,
      headers: { 'content-type': 'application/json' },
    });
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <AudioEncoderCard deviceId="yard" role="main" />
      </AsAdmin>
    </ApiContext>,
  );
  const card = await loaded('Main stream audio');
  expect(
    within(card).getByRole('combobox', { name: 'Main stream audio encoding' }),
  ).toHaveTextContent('G.711');
  expect(within(card).queryByRole('button', { name: 'Switch to AAC' })).toBeNull();
});

test('the encoding, sample rate and bitrate are chosen from what the camera offers and applied together', async () => {
  const { calls, user } = renderCard('gate');
  const card = await loaded('Main stream audio');
  const apply = within(card).getByRole('button', { name: 'Apply' });
  expect(apply).toBeDisabled();

  await chooseOption('Main stream audio sample rate', '48 kHz', user);
  await chooseOption('Main stream audio bitrate', '128 kbit/s', user);
  await user.click(apply);

  expect(
    await within(card).findByText('Applied. The camera holds the new settings.'),
  ).toBeInTheDocument();
  expect(puts(calls).map((call) => call.body)).toEqual(['{"sampleRateKhz":48,"bitrateKbps":128}']);

  // A new encoding brings the rate and bitrate inside what it offers.
  await chooseOption('Main stream audio encoding', 'G.711', user);
  expect(
    within(card).getByRole('combobox', { name: 'Main stream audio sample rate' }),
  ).toHaveTextContent('8 kHz');
  await user.click(within(card).getByRole('button', { name: 'Revert' }));
  expect(
    within(card).getByRole('combobox', { name: 'Main stream audio encoding' }),
  ).toHaveTextContent('AAC');
});

test('an off stream offers turn on audio only where the camera allows it', async () => {
  const { calls, user } = renderCard('orchard', 'sub');
  const card = await loaded('Sub stream audio');
  expect(within(card).getByText('Audio is off for this stream.')).toBeInTheDocument();
  await user.click(within(card).getByRole('button', { name: 'Turn on audio' }));
  expect(
    await within(card).findByRole('combobox', { name: 'Sub stream audio encoding' }),
  ).toHaveTextContent('G.711');
  expect(puts(calls).map((call) => [call.path, call.body])).toEqual([
    ['devices/orchard/streams/sub/audio-encoder', '{}'],
  ]);
  expect(within(card).queryByText('Audio is off for this stream.')).toBeNull();
});

test('an off stream the camera does not let be turned on says so and offers no button', async () => {
  renderCard('gantry');
  const card = await loaded('Main stream audio');
  expect(within(card).getByText('Audio is off for this stream.')).toBeInTheDocument();
  expect(within(card).queryByRole('button', { name: 'Turn on audio' })).toBeNull();
});

test('a camera with no audio input shows no audio encoder card', async () => {
  const { calls } = renderCard('dune');
  // The card says it reads the camera, then goes once the camera says it has no input.
  expect(screen.getByRole('region', { name: 'Main stream audio' })).toBeInTheDocument();
  await waitFor(() => {
    expect(screen.queryByRole('region', { name: 'Main stream audio' })).toBeNull();
  });
  expect(calls.map((call) => call.path)).toEqual(['devices/dune/streams/main/audio-encoder']);
});

test('a viewer gets no audio encoder card and nothing is asked of the camera', () => {
  const { calls } = renderCard('yard', 'main', true);
  expect(screen.queryByRole('region', { name: 'Main stream audio' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Switch to AAC' })).toBeNull();
  expect(calls).toEqual([]);
});

test('a first read is a skeleton of the rows the camera is about to fill', async () => {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  vi.spyOn(client, 'getAudioEncoder').mockReturnValue(new Promise(() => undefined));
  render(
    <ApiContext value={client}>
      <AsAdmin me={ADMIN_ME}>
        <AudioEncoderCard deviceId="yard" role="main" />
      </AsAdmin>
    </ApiContext>,
  );
  const card = await screen.findByRole('region', { name: 'Main stream audio' });
  const wait = within(card).getByRole('group', { name: 'Main stream audio' });
  expect(wait).toHaveAttribute('aria-busy', 'true');
  expect(within(wait).getAllByTestId('skeleton-bone').length).toBeGreaterThanOrEqual(6);
});

test('an edit cannot be applied while the card is a skeleton', async () => {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  const card = (reads: number) => (
    <ApiContext value={client}>
      <AsAdmin me={ADMIN_ME}>
        <AudioEncoderCard deviceId="yard" role="main" reads={reads} />
      </AsAdmin>
    </ApiContext>
  );
  const { rerender } = render(card(0));
  const region = await loaded('Main stream audio');
  await userEvent.click(
    within(region).getByRole('combobox', { name: 'Main stream audio encoding' }),
  );
  await userEvent.click(screen.getByRole('option', { name: 'AAC' }));
  expect(within(region).getByRole('button', { name: 'Apply' })).toBeEnabled();
  vi.spyOn(client, 'getAudioEncoder').mockReturnValue(new Promise(() => undefined));
  rerender(card(1));
  const waiting = await screen.findByRole('group', { name: 'Main stream audio' });
  expect(waiting).toHaveAttribute('aria-busy', 'true');
  expect(within(region).getByRole('button', { name: 'Apply' })).toBeDisabled();
  expect(within(region).getByRole('button', { name: 'Revert' })).toBeDisabled();
});
