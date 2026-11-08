import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { ApiError, createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME, createMockControlPlane } from '../api/mock';
import { PROBLEM_CAMERA_NO_STREAM } from '../api/types';
import { AdoptModal } from './AdoptModal';
import { AdoptProblem } from './AdoptProblem';
import { describeError } from './errors';

/*
 * Task 56: a camera that answers ONVIF and still cannot be added says which check failed. The mock's
 * Dahua (HTTPS on 443, one H.265 main profile) is adopted like any camera; its Snapshot lists a
 * JPEG profile only and gets the no-stream problem with the profile's reason.
 */

function renderWizard() {
  const box = createMockControlPlane();
  render(
    <ApiContext value={createApiClient({ fetch: (input, init) => box.fetch(input, init) })}>
      <AdoptModal onClose={vi.fn()} onAdopted={vi.fn()} />
    </ApiContext>,
  );
}

async function find(user: ReturnType<typeof userEvent.setup>, address: string) {
  const dialog = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.type(within(dialog).getByLabelText('Add by address'), address);
  await user.click(within(dialog).getByRole('button', { name: 'Find' }));
}

async function logIn(user: ReturnType<typeof userEvent.setup>) {
  const login = await screen.findByRole('dialog', { name: 'New camera found' });
  await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(login).getByLabelText('Password'), MOCK_ONVIF_PASSWORD);
  await user.click(within(login).getByRole('button', { name: 'Proceed' }));
  return login;
}

test('a Dahua-shaped camera over HTTPS is trusted on first use, logged in to and offered with its H.265 main stream', async () => {
  const user = userEvent.setup();
  renderWizard();
  await find(user, '203.0.113.10');

  const trust = await screen.findByRole('dialog', { name: "Check the camera's certificate" });
  await user.click(within(trust).getByRole('button', { name: 'Trust this certificate' }));
  await logIn(user);

  const roles = await screen.findByRole('dialog', { name: 'Assign streams' });
  expect(
    within(roles).getByRole('list', { name: 'Stream profiles' }).getElementsByTagName('li'),
  ).toHaveLength(1);
  expect(roles).toHaveTextContent(/MediaProfile_Channel1_MainStream.*H\.265, 1280×720, 25 fps/);
});

test('a camera that lists no stream the box can record is told so in the window, with the codec named', async () => {
  const user = userEvent.setup();
  renderWizard();
  await find(user, '203.0.113.20');
  const login = await logIn(user);

  const alert = await within(login).findByRole('alert');
  expect(alert).toHaveTextContent('The camera has no H.264 or H.265 stream');
  expect(alert).toHaveTextContent('None of the streams it lists is H.264 or H.265');
});

test('the problem of a camera with no usable stream lists each profile and its check under Details', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: (input, init) => box.fetch(input, init) });
  const error = await client
    .startAdoption({
      cameraId: 'found-snapshot',
      username: MOCK_ONVIF_USERNAME,
      password: MOCK_ONVIF_PASSWORD,
    })
    .then(
      () => null,
      (caught: unknown) => caught,
    );
  expect(error).toBeInstanceOf(ApiError);
  expect((error as ApiError).problem.type).toBe(PROBLEM_CAMERA_NO_STREAM);

  render(<AdoptProblem message={describeError(error)} />);

  const alert = screen.getByRole('alert');
  expect(alert).toHaveTextContent('The camera has no H.264 or H.265 stream');
  const details = within(alert).getByText('Details');
  expect(details.closest('details')).not.toHaveAttribute('open');
  await user.click(details);
  expect(details.closest('details')).toHaveAttribute('open');
  const items = within(within(alert).getByRole('list', { name: 'Streams left out' })).getAllByRole(
    'listitem',
  );
  expect(items).toHaveLength(1);
  expect(items[0]).toHaveTextContent('snap: Video format is not H.264 or H.265');
  expect(items[0]).toHaveTextContent('profile snap reports the video codec JPEG');
  // Nothing in it is an address or a login.
  expect(alert.textContent).not.toMatch(/rtsp|192\.|10\.0\.|password=/i);
});

test('a problem without profiles shows no Details, and an unknown reason is shown as sent', () => {
  const { rerender } = render(<AdoptProblem message={{ title: 'The camera lists no streams' }} />);
  expect(screen.queryByText('Details')).toBeNull();

  rerender(
    <AdoptProblem
      message={{
        title: 'x',
        profiles: [{ token: 'p0', reason: 'SomethingNew', detail: 'profile p0 did a new thing' }],
      }}
    />,
  );
  expect(screen.getByRole('list', { name: 'Streams left out' })).toHaveTextContent(
    'p0: SomethingNew',
  );
});
