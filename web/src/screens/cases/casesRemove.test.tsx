import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { AREAS } from '../areas';
import { CasePage } from './CasePage';
import { CLOSED_LINE, KEPT_LINE } from './caseText';

afterEach(cleanup);

function renderCase(caseId: string) {
  const mock = createMockControlPlane(Date.now(), {});
  const fetch: Fetch = (input, init) => mock.fetch(input, init);
  const api = createApiClient({ fetch });
  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <CasePage caseId={caseId} />
      </AsAdmin>
    </ApiContext>,
  );
  return api;
}

test('removing a clip asks first and says the footage is no longer kept', async () => {
  const user = userEvent.setup();
  const api = renderCase('shed-break-in');

  const remove = async () =>
    (await screen.findAllByRole('button', { name: /^Remove the clip/ }))[0] as HTMLElement;
  await user.click(await remove());
  const dialog = await screen.findByRole('dialog', { name: 'Remove this clip?' });
  expect(dialog).toHaveTextContent('no longer kept');
  expect(dialog).toHaveTextContent('note is dropped');
  expect((await api.getCase('shed-break-in')).clips).toHaveLength(3);

  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect((await api.getCase('shed-break-in')).clips).toHaveLength(3);

  await user.click(await remove());
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Remove clip' }),
  );
  await waitFor(async () => {
    expect((await api.getCase('shed-break-in')).clips).toHaveLength(2);
  });
});

test('a closed case says its footage ages out and its dialogs do not promise a lock', async () => {
  const user = userEvent.setup();
  const mock = createMockControlPlane(Date.now(), {});
  const fetch: Fetch = (input, init) => mock.fetch(input, init);
  const api = createApiClient({ fetch });
  await api.updateCase('shed-break-in', { status: 'closed' });
  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <CasePage caseId="shed-break-in" />
      </AsAdmin>
    </ApiContext>,
  );

  expect(await screen.findByText(CLOSED_LINE)).toBeInTheDocument();
  expect(screen.queryByText(KEPT_LINE)).toBeNull();

  await user.click(
    (await screen.findAllByRole('button', { name: /^Remove the clip/ }))[0] as HTMLElement,
  );
  const dialog = await screen.findByRole('dialog', { name: 'Remove this clip?' });
  expect(dialog).toHaveTextContent('note is dropped');
  expect(dialog).not.toHaveTextContent('no longer kept');
});

test('an empty case points to the area by the name the app gives it', async () => {
  renderCase('parcel');
  const recordings = AREAS.find((area) => area.id === 'timeline')?.label ?? '';
  expect(await screen.findByText('No clips yet')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: `Open ${recordings}` })).toBeInTheDocument();
});
