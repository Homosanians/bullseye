import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type Fetch } from '../../api/client';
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

const BUSY = new ApiError({ type: 'about:blank', title: 'The server is busy', status: 503 });

test.each([
  {
    what: 'removing a clip',
    call: 'removeClip' as const,
    open: async () =>
      (await screen.findAllByRole('button', { name: /^Remove the clip/ }))[0] as HTMLElement,
    title: 'Remove this clip?',
    confirm: 'Remove clip',
  },
  {
    what: 'deleting a case',
    call: 'deleteCase' as const,
    open: () => screen.findByRole('button', { name: 'Delete case' }),
    title: 'Delete this case?',
    confirm: 'Delete case',
  },
])('$what waits for the server, and a refusal stays on the question', async (one) => {
  const user = userEvent.setup();
  const api = renderCase('shed-break-in');
  let refuse: () => void = () => undefined;
  const asked = vi.spyOn(api, one.call).mockImplementationOnce(
    () =>
      new Promise<never>((_resolve, reject) => {
        refuse = () => {
          reject(BUSY);
        };
      }),
  );
  await user.click(await one.open());
  const dialog = await screen.findByRole('dialog', { name: one.title });
  const confirm = within(dialog).getByRole('button', { name: one.confirm });
  await user.click(confirm);

  expect(dialog).toBeInTheDocument();
  expect(confirm).toHaveAttribute('aria-busy', 'true');
  refuse();
  await waitFor(() => {
    expect(confirm).toHaveAccessibleDescription('The server is busy');
  });
  expect(dialog).toBeInTheDocument();

  await user.click(confirm);
  await waitFor(() => {
    expect(dialog).not.toBeInTheDocument();
  });
  expect(asked).toHaveBeenCalledTimes(2);
});

test('a refusal that comes after Cancel brings the question back with its reason', async () => {
  const user = userEvent.setup();
  const api = renderCase('shed-break-in');
  let refuse: () => void = () => undefined;
  vi.spyOn(api, 'removeClip').mockImplementationOnce(
    () =>
      new Promise<never>((_resolve, reject) => {
        refuse = () => {
          reject(BUSY);
        };
      }),
  );
  await user.click(
    (await screen.findAllByRole('button', { name: /^Remove the clip/ }))[0] as HTMLElement,
  );
  const dialog = await screen.findByRole('dialog', { name: 'Remove this clip?' });
  await user.click(within(dialog).getByRole('button', { name: 'Remove clip' }));
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  refuse();
  const again = await screen.findByRole('dialog', { name: 'Remove this clip?' });
  expect(within(again).getByRole('button', { name: 'Remove clip' })).toHaveAccessibleDescription(
    'The server is busy',
  );
});

test("one clip's answer leaves another clip's question alone", async () => {
  const user = userEvent.setup();
  const api = renderCase('shed-break-in');
  let answer: () => void = () => undefined;
  const removals = async () =>
    (await screen.findAllByRole('button', { name: /^Remove the clip/ })) as [
      HTMLElement,
      HTMLElement,
    ];
  const asked = vi.spyOn(api, 'removeClip');
  const ask = async (at: 0 | 1) => {
    await user.click((await removals())[at]);
    return within(await screen.findByRole('dialog', { name: 'Remove this clip?' }));
  };

  // The first is refused, then cancelled: the second's question does not carry its reason.
  asked.mockRejectedValueOnce(BUSY);
  let question = await ask(0);
  await user.click(question.getByRole('button', { name: 'Remove clip' }));
  await waitFor(() => {
    expect(question.getByRole('button', { name: 'Remove clip' })).toHaveAccessibleDescription(
      'The server is busy',
    );
  });
  await user.click(question.getByRole('button', { name: 'Cancel' }));
  question = await ask(1);
  expect(question.getByRole('button', { name: 'Remove clip' })).not.toHaveAccessibleDescription();
  await user.click(question.getByRole('button', { name: 'Cancel' }));

  // The first goes after its question was cancelled: the second's stays open.
  asked.mockImplementationOnce(
    () =>
      new Promise<void>((resolve) => {
        answer = resolve;
      }),
  );
  question = await ask(0);
  await user.click(question.getByRole('button', { name: 'Remove clip' }));
  await user.click(question.getByRole('button', { name: 'Cancel' }));
  await ask(1);
  answer();
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Remove clip' })).not.toHaveAttribute('aria-busy');
  });
  expect(screen.getByRole('dialog', { name: 'Remove this clip?' })).toBeInTheDocument();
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
