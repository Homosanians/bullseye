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

test('a refusal that comes after Cancel is said on the page, and opens no question', async () => {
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
  await waitFor(() => {
    expect(screen.getByRole('alert')).toHaveTextContent(/was not removed\. The server is busy/);
  });
  // The question names no clip: one that opened by itself would be taken for the clip being looked at.
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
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

/** An answer given by hand, so that it comes when the test wants it. */
function byHand() {
  let refuse: () => void = () => undefined;
  let answer: () => void = () => undefined;
  const call = () =>
    new Promise<void>((resolve, reject) => {
      answer = resolve;
      refuse = () => {
        reject(BUSY);
      };
    });
  return {
    call,
    answer: () => {
      answer();
    },
    refuse: () => {
      refuse();
    },
  };
}

/** The case's page with the remove buttons of its first two clips, and the clips themselves. */
async function twoClips() {
  const user = userEvent.setup();
  const api = renderCase('shed-break-in');
  const buttons = await screen.findAllByRole('button', { name: /^Remove the clip/ });
  const { clips } = await api.getCase('shed-break-in');
  const ask = async (at: 0 | 1) => {
    await user.click(buttons[at] as HTMLElement);
    return screen.findByRole('dialog', { name: 'Remove this clip?' });
  };
  const press = (name: string) => user.click(screen.getByRole('button', { name }));
  return { user, api, ask, press, first: clips[0]?.id ?? '', second: clips[1]?.id ?? '' };
}

test("a clip refused late never takes another clip's question: confirming removes the one it was asked for", async () => {
  const { api, ask, press, first, second } = await twoClips();
  const late = byHand();
  const removals = vi.spyOn(api, 'removeClip').mockImplementationOnce(late.call);
  await ask(0);
  await press('Remove clip');
  await press('Cancel');
  const question = await ask(1);
  const asked = question.innerHTML;

  late.refuse();
  // Long enough for the refusal to be drawn, were it to be.
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(screen.getByRole('dialog')).toBe(question);
  expect(question.innerHTML).toBe(asked);

  await press('Remove clip');
  await waitFor(() => {
    expect(question).not.toBeInTheDocument();
  });
  expect(removals.mock.calls.map(([, clip]) => clip)).toEqual([first, second]);
  const left = (await api.getCase('shed-break-in')).clips.map((clip) => clip.id);
  expect(left).toContain(first);
  expect(left).not.toContain(second);
  // The first is still there, and the page says so and why.
  expect(screen.getByRole('alert')).toHaveTextContent(/was not removed\. The server is busy/);
});

test('a clip refused late never takes the place of the question about the whole case', async () => {
  const { user, api, ask, press } = await twoClips();
  const late = byHand();
  vi.spyOn(api, 'removeClip').mockImplementationOnce(late.call);
  const deletion = vi.spyOn(api, 'deleteCase');
  await ask(0);
  await press('Remove clip');
  await press('Cancel');
  await press('Delete case');
  const question = await screen.findByRole('dialog', { name: 'Delete this case?' });
  late.refuse();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(screen.getByRole('dialog')).toBe(question);
  await user.click(within(question).getByRole('button', { name: 'Cancel' }));
  expect(deletion).not.toHaveBeenCalled();
  expect(screen.getByRole('alert')).toHaveTextContent(/was not removed\. The server is busy/);
});

test('the reason of a refusal is in words on the page once its question is put away', async () => {
  const { user, api, ask, press } = await twoClips();
  vi.spyOn(api, 'removeClip').mockRejectedValueOnce(BUSY);
  const question = await ask(0);
  await press('Remove clip');
  await waitFor(() => {
    expect(
      within(question).getByRole('button', { name: 'Remove clip' }),
    ).toHaveAccessibleDescription('The server is busy');
  });
  await user.click(within(question).getByRole('button', { name: 'Cancel' }));
  expect(screen.getByRole('alert')).toHaveTextContent(/was not removed\. The server is busy/);
});

test("deleting the case stays busy when a clip's answer comes, and is sent once", async () => {
  const { api, ask, press } = await twoClips();
  const clip = byHand();
  vi.spyOn(api, 'removeClip').mockImplementationOnce(clip.call);
  const whole = byHand();
  const deletion = vi.spyOn(api, 'deleteCase').mockImplementation(whole.call);
  await ask(0);
  await press('Remove clip');
  await press('Cancel');
  await press('Delete case');
  const question = await screen.findByRole('dialog', { name: 'Delete this case?' });
  const confirm = within(question).getByRole('button', { name: 'Delete case' });
  expect(confirm).not.toHaveAttribute('aria-busy');
  await userEvent.click(confirm);
  expect(confirm).toHaveAttribute('aria-busy', 'true');

  clip.answer();
  await waitFor(() => {
    expect(document.querySelectorAll('[aria-label^="Remove the clip"]')).toHaveLength(2);
  });
  expect(confirm).toHaveAttribute('aria-busy', 'true');
  await userEvent.click(confirm);
  expect(deletion).toHaveBeenCalledTimes(1);
});

test('a case deleted after its page was left takes nobody away from where they went', async () => {
  const user = userEvent.setup();
  const mock = createMockControlPlane(Date.now(), {});
  const api = createApiClient({ fetch: (input, init) => mock.fetch(input, init) });
  window.location.hash = '#/cases/shed-break-in';
  const { unmount } = render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <CasePage caseId="shed-break-in" />
      </AsAdmin>
    </ApiContext>,
  );
  const whole = byHand();
  vi.spyOn(api, 'deleteCase').mockImplementation(whole.call);
  await user.click(await screen.findByRole('button', { name: 'Delete case' }));
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete case' }),
  );
  window.location.hash = '#/live';
  unmount();
  whole.answer();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(window.location.hash).toBe('#/live');
  window.location.hash = '';
});

test('a refusal that comes late leaves the focus with whoever is typing', async () => {
  const { user, api, ask, press } = await twoClips();
  const late = byHand();
  vi.spyOn(api, 'removeClip').mockImplementationOnce(late.call);
  const saved = vi.spyOn(api, 'updateCase');
  await ask(0);
  await press('Remove clip');
  await press('Cancel');
  const summary = screen.getByRole('textbox', { name: 'Summary' });
  await user.click(summary);
  await user.type(summary, 'Two people');
  late.refuse();
  await waitFor(() => {
    expect(screen.getByRole('alert')).toHaveTextContent(/was not removed\. The server is busy/);
  });
  expect(summary).toHaveFocus();
  expect(saved).not.toHaveBeenCalled();
});

test('a refusal takes the focus once, not again each time a question closes', async () => {
  const { user, api, ask, press } = await twoClips();
  vi.spyOn(api, 'removeClip').mockRejectedValueOnce(BUSY);
  const question = await ask(0);
  await press('Remove clip');
  await waitFor(() => {
    expect(
      within(question).getByRole('button', { name: 'Remove clip' }),
    ).toHaveAccessibleDescription('The server is busy');
  });
  await press('Cancel');
  expect(screen.getByRole('alert')).toHaveFocus();
  await ask(1);
  await user.keyboard('{Escape}');
  expect(screen.getAllByRole('button', { name: /^Remove the clip/ })[1]).toHaveFocus();
  expect(screen.getByRole('alert')).toHaveTextContent(/was not removed/);
});

test('a refused clip and a case that could not be closed are both said', async () => {
  const { api, ask, press } = await twoClips();
  vi.spyOn(api, 'removeClip').mockRejectedValueOnce(BUSY);
  vi.spyOn(api, 'updateCase').mockRejectedValueOnce(
    new ApiError({ type: 'about:blank', title: 'The disk is full', status: 507 }),
  );
  const question = await ask(0);
  await press('Remove clip');
  await waitFor(() => {
    expect(
      within(question).getByRole('button', { name: 'Remove clip' }),
    ).toHaveAccessibleDescription('The server is busy');
  });
  await press('Cancel');
  await press('Mark as closed');
  expect(await screen.findByText('The disk is full')).toBeInTheDocument();
  expect(screen.getByText(/was not removed\. The server is busy/)).toBeInTheDocument();
});
