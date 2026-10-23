import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME, createMockControlPlane } from '../api/mock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { AdoptModal } from './AdoptModal';

/*
 * The last, optional step of adding a camera that reports PTZ (Task 66): test it now, or skip. The mocked
 * box adds Barn as a camera without PTZ, so the capabilities of the new camera are stood in for.
 */

afterEach(() => {
  vi.unstubAllGlobals();
});

async function addBarn(ptz: boolean) {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: box.fetch });
  if (ptz) {
    const real = await client.getPtzCapabilities('yard');
    vi.spyOn(client, 'getPtzCapabilities').mockResolvedValue(real);
    const tested = await client.testPtz('yard', true);
    vi.spyOn(client, 'testPtz').mockResolvedValue(tested);
  }
  const onAdopted = vi.fn();
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={fakeSockets().create}>
        <AdoptModal onClose={() => undefined} onAdopted={onAdopted} />
      </LiveSocketContext>
    </ApiContext>,
  );
  const user = userEvent.setup();
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(await within(find).findByRole('button', { name: /Barn/ }));
  const login = screen.getByRole('dialog', { name: 'New camera found' });
  await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(login).getByLabelText('Password'), MOCK_ONVIF_PASSWORD);
  await user.click(within(login).getByRole('button', { name: 'Proceed' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Assign streams' })).getByRole('button', {
      name: 'Continue',
    }),
  );
  const tune = await screen.findByRole('dialog', { name: 'Tune streams' });
  await user.click(within(tune).getByRole('button', { name: 'Skip' }));
  const test = await screen.findByRole('dialog', { name: 'Test streams' });
  await within(test).findByRole('table', { name: 'Measured streams' });
  await user.click(within(test).getByRole('button', { name: 'Start recording' }));
  return { user, onAdopted };
}

test('a camera without PTZ is added at once', async () => {
  const { onAdopted } = await addBarn(false);
  await waitFor(() => {
    expect(onAdopted).toHaveBeenCalledTimes(1);
  });
  expect(screen.queryByRole('dialog', { name: 'Test PTZ' })).toBeNull();
});

test('a camera that reports PTZ is offered the test, and Skip is the default', async () => {
  const { user, onAdopted } = await addBarn(true);
  const step = await screen.findByRole('dialog', { name: 'Test PTZ' });
  expect(onAdopted).not.toHaveBeenCalled();
  const skip = within(step).getByRole('button', { name: 'Skip' });
  await waitFor(() => {
    expect(skip).toHaveFocus();
  });
  await user.click(skip);
  expect(onAdopted).toHaveBeenCalledWith(expect.objectContaining({ id: 'barn' }));
});

test('Test PTZ asks for the same consent as the settings, runs, and shows what passed', async () => {
  const { user, onAdopted } = await addBarn(true);
  const step = await screen.findByRole('dialog', { name: 'Test PTZ' });
  await user.click(within(step).getByRole('button', { name: 'Test PTZ…' }));
  const consent = await screen.findByRole('dialog', { name: 'Run PTZ self-test' });
  expect(consent).toHaveTextContent('moves the camera');
  expect(consent).toHaveTextContent('one test preset stays on it');
  expect(onAdopted).not.toHaveBeenCalled();
  await user.click(within(consent).getByRole('button', { name: 'Run the test' }));
  const done = await screen.findByRole('dialog', { name: 'PTZ self-test result' });
  expect(done).toHaveTextContent('Moves when told to');
  await user.click(within(done).getByRole('button', { name: 'Done' }));
  expect(onAdopted).toHaveBeenCalledTimes(1);
});
