import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi, type Mock } from 'vitest';
import { ApiError, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { MeContext } from '../api/permissions';
import { PERMISSIONS, type Me, type ModesView } from '../api/types';
import { ModeButton } from './ModeButton';

afterEach(() => {
  vi.unstubAllGlobals();
});

const ADMIN = { isAdmin: true, permissions: [...PERMISSIONS] } as Me;
const VIEW_ONLY = {
  isAdmin: false,
  permissions: ['live', 'playback', 'playbackDownload'],
} as Me;

/** 18:00 UTC: a time the hold line names. */
const SIX_PM = new Date(Date.UTC(2026, 10, 24, 18)).toISOString();

function view(overrides: Partial<ModesView> = {}): ModesView {
  return {
    active: { mode: 'home', reason: 'schedule', until: null },
    modes: [
      { id: 'home', builtIn: true },
      { id: 'away', builtIn: true },
    ],
    schedule: null,
    manual: null,
    nextChange: SIX_PM,
    ...overrides,
  };
}

const ANNAS_SWITCH: NonNullable<ModesView['manual']> = {
  mode: 'away',
  setAt: new Date(Date.UTC(2026, 10, 24, 9)).toISOString(),
  hold: 'schedule',
  by: { kind: 'user', id: 'u1', name: 'Usera' },
};

const AWAY_BY_ANNA = view({
  active: { mode: 'away', reason: 'manual_until', until: SIX_PM },
  manual: ANNAS_SWITCH,
});

function phone(on: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: on,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

function setup(
  first: ModesView,
  {
    me = ADMIN,
    switchMode = vi.fn(() => Promise.resolve(AWAY_BY_ANNA)),
  }: { me?: Me; switchMode?: Mock<(mode: string, hold: string) => Promise<ModesView>> } = {},
) {
  const fakes = {
    getModes: vi.fn(() => Promise.resolve(first)),
    switchMode,
    backToSchedule: vi.fn(() => Promise.resolve(view())),
  };
  render(
    <ApiContext value={fakes as unknown as ApiClient}>
      <MeContext value={me}>
        <ModeButton />
      </MeContext>
    </ApiContext>,
  );
  return fakes;
}

const dialog = () => screen.getByRole('dialog', { hidden: true });

test('shows name on desktop, icon only on phone', async () => {
  phone(false);
  setup(AWAY_BY_ANNA);
  const button = await screen.findByRole('button', { name: 'Mode: Away' });
  // "Away mode", never the bare name: a site may be called Home too.
  expect(button).toHaveTextContent(/^Away mode$/);
  // Its tooltip is the reason, never a status.
  expect(button).toHaveAttribute(
    'title',
    expect.stringMatching(/^Away, switched by Usera, until /),
  );
  expect(button.querySelector('[data-tone]')).toBeNull();
});

test('its box is there before the answer, and a failed read is a disabled button with the reason', async () => {
  phone(false);
  let refuse: (error: unknown) => void = () => undefined;
  render(
    <ApiContext
      value={
        {
          getModes: () =>
            new Promise<ModesView>((_, reject) => {
              refuse = reject;
            }),
        } as unknown as ApiClient
      }
    >
      <ModeButton />
    </ApiContext>,
  );
  const pending = screen.getByRole('button', { name: 'Mode' });
  expect(pending).toHaveAttribute('aria-disabled', 'true');
  expect(pending).toHaveAttribute('aria-busy', 'true');
  expect(pending.querySelectorAll('[data-testid="skeleton-bone"]')).toHaveLength(2);

  refuse(
    new ApiError({ type: 'about:blank', title: 'Server error', status: 500, detail: 'It broke.' }),
  );

  await waitFor(() => {
    expect(pending).not.toHaveAttribute('aria-busy');
  });
  expect(pending).toHaveAttribute('aria-disabled', 'true');
  expect(pending).toHaveAttribute('title', 'The mode could not be read: It broke.');
  expect(pending).toHaveAccessibleDescription('The mode could not be read: It broke.');
  await userEvent.click(pending);
  expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
});

test('on a phone the button is the icon alone, named the same, and opens a bottom sheet', async () => {
  phone(true);
  setup(AWAY_BY_ANNA);
  const button = await screen.findByRole('button', { name: 'Mode: Away' });
  expect(button).not.toHaveTextContent('Away');

  await userEvent.click(button);

  expect(screen.getByTestId('sheet-scrim')).toBeInTheDocument();
  expect(screen.getByRole('dialog', { name: 'Mode' })).toBeInTheDocument();
});

test('switches with hold: until the schedule changes is the default, and the popup closes on success', async () => {
  phone(false);
  let answer: (value: ModesView) => void = () => undefined;
  const api = setup(view(), {
    switchMode: vi.fn(
      () =>
        new Promise<ModesView>((resolve) => {
          answer = resolve;
        }),
    ),
  });
  await userEvent.click(await screen.findByRole('button', { name: 'Mode: Home' }));

  // The focus starts on the mode to switch to: Away, as Home is on.
  const away = within(dialog()).getByRole('radio', { name: 'Away', hidden: true });
  expect(away).toBeChecked();
  expect(away).toHaveFocus();
  const hold = within(dialog()).getByRole('radio', {
    name: /^Until the schedule changes \(.+\)$/,
    hidden: true,
  });
  expect(hold).toBeChecked();

  const go = within(dialog()).getByRole('button', { name: 'Switch to Away', hidden: true });
  await userEvent.click(go);
  expect(go).toHaveAttribute('aria-busy', 'true');
  await userEvent.click(go);
  expect(api.switchMode).toHaveBeenCalledTimes(1);
  expect(api.switchMode).toHaveBeenCalledWith('away', 'schedule');

  answer(AWAY_BY_ANNA);

  await waitFor(() => {
    expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
  });
  expect(screen.getByRole('button', { name: 'Mode: Away' })).toHaveFocus();
});

test('until I change it sends indefinite', async () => {
  phone(false);
  const api = setup(view());
  await userEvent.click(await screen.findByRole('button', { name: 'Mode: Home' }));
  await userEvent.click(
    within(dialog()).getByRole('radio', { name: 'Until I change it', hidden: true }),
  );
  await userEvent.click(
    within(dialog()).getByRole('button', { name: 'Switch to Away', hidden: true }),
  );
  expect(api.switchMode).toHaveBeenCalledWith('away', 'indefinite');
});

test('hides hold with no change ahead', async () => {
  phone(false);
  const api = setup(view({ nextChange: null }));
  await userEvent.click(await screen.findByRole('button', { name: 'Mode: Home' }));
  expect(within(dialog()).queryByRole('radiogroup', { name: 'How long', hidden: true })).toBeNull();
  expect(within(dialog()).queryByText('Until I change it')).toBeNull();
  await userEvent.click(
    within(dialog()).getByRole('button', { name: 'Switch to Away', hidden: true }),
  );
  expect(api.switchMode).toHaveBeenCalledWith('away', 'schedule');
});

test('back to the schedule', async () => {
  phone(false);
  const api = setup(AWAY_BY_ANNA);
  await userEvent.click(await screen.findByRole('button', { name: 'Mode: Away' }));
  expect(dialog()).toHaveTextContent(/Away, switched by Usera, until /);

  await userEvent.click(
    within(dialog()).getByRole('button', { name: 'Back to the schedule', hidden: true }),
  );

  expect(api.backToSchedule).toHaveBeenCalledTimes(1);
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
  });
  expect(screen.getByRole('button', { name: 'Mode: Home' })).toBeInTheDocument();
});

test('no Back to the schedule while the schedule decides', async () => {
  phone(false);
  setup(view());
  await userEvent.click(await screen.findByRole('button', { name: 'Mode: Home' }));
  expect(
    within(dialog()).queryByRole('button', { name: 'Back to the schedule', hidden: true }),
  ).toBeNull();
});

test('read only without switch_mode', async () => {
  phone(false);
  const api = setup(AWAY_BY_ANNA, { me: VIEW_ONLY });
  await userEvent.click(await screen.findByRole('button', { name: 'Mode: Away' }));

  expect(dialog()).toHaveTextContent(/Away, switched by Usera, until /);
  expect(within(dialog()).queryByRole('radio', { hidden: true })).toBeNull();
  expect(within(dialog()).queryByRole('button', { hidden: true })).toBeNull();
  expect(api.switchMode).not.toHaveBeenCalled();
});

test('a refusal is marked on the button that asked, and the popup stays', async () => {
  phone(false);
  const refused = new ApiError({
    type: 'urn:bullseye:problem:forbidden',
    title: 'You may not do this',
    status: 403,
    detail: 'Your account may not switch the mode.',
  });
  const api = setup(view(), {
    switchMode: vi
      .fn<(mode: string, hold: string) => Promise<ModesView>>()
      .mockImplementationOnce(() => Promise.reject(refused))
      .mockImplementationOnce(() => Promise.resolve(AWAY_BY_ANNA)),
  });
  await userEvent.click(await screen.findByRole('button', { name: 'Mode: Home' }));
  const go = within(dialog()).getByRole('button', { name: 'Switch to Away', hidden: true });
  await userEvent.click(go);

  // The same button, its label kept: the ring, the reason on its tooltip and in its description.
  await waitFor(() => {
    expect(go).toHaveAttribute('data-save-failed');
  });
  expect(go).toHaveTextContent('Switch to Away');
  expect(go).toHaveAttribute('title', 'Your account may not switch the mode.');
  expect(go).toHaveAttribute('aria-description', 'Your account may not switch the mode.');
  expect(within(dialog()).queryByRole('alert', { hidden: true })).toBeNull();
  expect(dialog()).not.toHaveTextContent('Try again');

  await userEvent.click(go);

  expect(api.switchMode).toHaveBeenCalledTimes(2);
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
  });
});

test('Escape closes the popup and gives the focus back to the button', async () => {
  phone(false);
  setup(view());
  const button = await screen.findByRole('button', { name: 'Mode: Home' });
  await userEvent.click(button);
  await userEvent.keyboard('{Escape}');
  expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
  expect(button).toHaveFocus();
});

test('no middle dot', async () => {
  phone(false);
  for (const shown of [
    view(),
    AWAY_BY_ANNA,
    view({
      active: { mode: 'away', reason: 'manual_held', until: null },
      manual: { ...ANNAS_SWITCH, hold: 'indefinite' },
    }),
    view({
      active: { mode: 'away', reason: 'manual_no_scheduled_change', until: null },
      manual: { ...ANNAS_SWITCH, by: null },
      nextChange: null,
    }),
  ]) {
    const { unmount } = render(
      <ApiContext
        value={
          {
            getModes: () => Promise.resolve(shown),
            switchMode: vi.fn(),
            backToSchedule: vi.fn(),
          } as unknown as ApiClient
        }
      >
        <ModeButton />
      </ApiContext>,
    );
    const button = await screen.findByRole('button', { name: /^Mode: / });
    await userEvent.click(button);
    expect(document.body.textContent).not.toContain('·');
    expect(button.getAttribute('title')).not.toContain('·');
    unmount();
  }
});
