import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import {
  MOCK_ADMIN_PASSWORD,
  MOCK_ADMIN_USERNAME,
  createMockControlPlane,
  type MockControlPlane,
} from '../api/mock';
import { sessionLost } from '../api/sessionLost';
import {
  PROBLEM_SESSION_REQUIRED,
  PROBLEM_SETUP_DONE,
  PROBLEM_TOO_MANY_ATTEMPTS,
  PROBLEM_VALIDATION,
  type Health,
} from '../api/types';
import { HealthIndicator } from './HealthIndicator';
import { SessionGate } from './SessionGate';
import { UserMenu } from './UserMenu';

afterEach(() => {
  window.location.hash = '';
});

const problem = (status: number, body: object, headers: Record<string, string> = {}) =>
  new Response(JSON.stringify({ status, title: 'x', ...body }), {
    status,
    headers: { 'Content-Type': 'application/problem+json', ...headers },
  });

/** The mock, except where `reply` answers a request itself; an Error fails the fetch. */
function intercept(
  box: MockControlPlane,
  reply: (
    method: string,
    path: string,
    calls: number,
  ) => Response | Error | Promise<Response> | undefined,
): { fetch: Fetch; calls: string[] } {
  const calls: string[] = [];
  return {
    calls,
    fetch: (input, init) => {
      const method = init?.method ?? 'GET';
      const path = input.replace(/^api\/v1\//, '');
      calls.push(`${method} ${path}`);
      const answer = reply(
        method,
        path,
        calls.filter((call) => call === `${method} ${path}`).length,
      );
      if (answer === undefined) return box.fetch(input, init);
      return answer instanceof Error ? Promise.reject(answer) : Promise.resolve(answer);
    },
  };
}

function renderGate(box: MockControlPlane = createMockControlPlane(), fetch: Fetch = box.fetch) {
  const client = createApiClient({
    fetch,
    onSessionLost: () => {
      sessionLost.raise();
    },
  });
  return render(
    <ApiContext value={client}>
      <SessionGate>
        {(session, signOut) => (
          <div>
            <p>Signed in as {session.userName}</p>
            <button type="button" onClick={signOut}>
              Sign out
            </button>
            <button type="button" onClick={() => void client.listDevices().catch(() => undefined)}>
              Load devices
            </button>
          </div>
        )}
      </SessionGate>
    </ApiContext>,
  );
}

/** The alert, once its text has been put in: the region is mounted empty on purpose. */
async function filledAlert(scope: { findByRole: (role: 'alert') => Promise<HTMLElement> }) {
  const alert = await scope.findByRole('alert');
  await waitFor(() => {
    expect(alert).not.toBeEmptyDOMElement();
  });
  return alert;
}

async function signInForm(box: MockControlPlane, fetch?: Fetch) {
  box.signOut();
  renderGate(box, fetch);
  return screen.findByRole('form', { name: 'Sign in' });
}

test('a signed-in user sees the app, and signing out shows the sign-in form', async () => {
  const user = userEvent.setup();
  renderGate();

  expect(await screen.findByText('Signed in as Admin')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Sign out' }));

  expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
  expect(screen.queryByText('Signed in as Admin')).not.toBeInTheDocument();
});

test('nothing of the app is shown, and nothing else is asked, before the server says who is signed in', async () => {
  const box = createMockControlPlane();
  const { fetch, calls } = intercept(box, () => undefined);
  renderGate(box, fetch);

  expect(screen.queryByText(/Signed in as/)).not.toBeInTheDocument();
  await screen.findByText('Signed in as Admin');
  expect(calls).toEqual(['GET session']);
});

test('the first field has the focus when the form appears', async () => {
  const form = await signInForm(createMockControlPlane());

  expect(within(form).getByLabelText('Username')).toHaveFocus();
});

test('the password is offered to a password manager as the login of this site', async () => {
  const form = await signInForm(createMockControlPlane());

  const password = within(form).getByLabelText('Password');
  expect(password).toHaveAttribute('type', 'password');
  expect(password).toHaveAttribute('autocomplete', 'current-password');
  expect(within(form).getByLabelText('Username')).toHaveAttribute('autocomplete', 'username');
});

test('a wrong password is announced, takes the focus, empties the password and keeps the name', async () => {
  const user = userEvent.setup();
  const form = await signInForm(createMockControlPlane());

  await user.type(within(form).getByLabelText('Username'), MOCK_ADMIN_USERNAME);
  await user.type(within(form).getByLabelText('Password'), 'not-the-password');
  await user.click(within(form).getByRole('button', { name: 'Sign in' }));

  const alert = await filledAlert(within(form));
  expect(alert).toHaveTextContent('The user name or password is wrong');
  expect(alert).not.toHaveTextContent('not-the-password');
  expect(alert).toHaveFocus();
  expect(within(form).getByLabelText('Username')).toHaveValue(MOCK_ADMIN_USERNAME);
  expect(within(form).getByLabelText('Password')).toHaveValue('');
});

test('the right password opens the app, by keyboard alone', async () => {
  const user = userEvent.setup();
  const form = await signInForm(createMockControlPlane());

  await user.keyboard(MOCK_ADMIN_USERNAME);
  await user.tab();
  expect(within(form).getByLabelText('Password')).toHaveFocus();
  await user.keyboard(MOCK_ADMIN_PASSWORD);
  await user.keyboard('{Enter}');

  expect(await screen.findByText('Signed in as Admin')).toBeInTheDocument();
});

test('the request carries the typed login, and the form is shut while it is on its way', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  let release: (response: Response) => void = () => undefined;
  const bodies: unknown[] = [];
  box.signOut();
  renderGate(box, (input, init) => {
    if (init?.method === 'POST') {
      bodies.push(JSON.parse(typeof init.body === 'string' ? init.body : ''));
      return new Promise<Response>((resolve) => {
        release = resolve;
      });
    }
    return box.fetch(input, init);
  });
  const form = await screen.findByRole('form', { name: 'Sign in' });

  await user.type(within(form).getByLabelText('Username'), 'admin');
  await user.type(within(form).getByLabelText('Password'), 'secret-word');
  await user.click(within(form).getByRole('button', { name: 'Sign in' }));

  expect(bodies).toEqual([{ username: 'admin', password: 'secret-word' }]);
  expect(within(form).getByLabelText('Username')).toBeDisabled();
  expect(within(form).getByLabelText('Password')).toBeDisabled();
  expect(within(form).getByRole('button', { name: 'Sign in' })).toBeDisabled();
  expect(within(form).getByLabelText('Password')).toHaveValue('');

  release(Response.json({ state: 'signedIn', userName: 'admin' }));
  expect(await screen.findByText('Signed in as admin')).toBeInTheDocument();
});

test('too many attempts says how long to wait, and the wait is never echoed from the input', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path) =>
    method === 'POST' && path === 'session'
      ? problem(
          429,
          { type: PROBLEM_TOO_MANY_ATTEMPTS, title: 'Too many sign-in attempts' },
          { 'Retry-After': '90' },
        )
      : undefined,
  );
  const form = await signInForm(box, fetch);

  await user.type(within(form).getByLabelText('Username'), 'admin');
  await user.type(within(form).getByLabelText('Password'), 'whatever');
  await user.click(within(form).getByRole('button', { name: 'Sign in' }));

  const alert = await filledAlert(within(form));
  expect(alert).toHaveTextContent('Too many attempts. Try again in 90 seconds.');
  expect(alert).toHaveFocus();
});

test('too many attempts without a wait still says to wait', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path) =>
    method === 'POST' && path === 'session'
      ? problem(429, { type: PROBLEM_TOO_MANY_ATTEMPTS })
      : undefined,
  );
  const form = await signInForm(box, fetch);

  await user.type(within(form).getByLabelText('Username'), 'admin');
  await user.type(within(form).getByLabelText('Password'), 'whatever');
  await user.click(within(form).getByRole('button', { name: 'Sign in' }));

  expect(await filledAlert(within(form))).toHaveTextContent(
    'Too many attempts. Try again in a while.',
  );
});

test('a sign-in that gets no answer, or one that cannot be read, says which', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path, calls) => {
    if (method !== 'POST' || path !== 'session') return undefined;
    return calls === 1
      ? new TypeError('Failed to fetch')
      : new Response('<html></html>', { status: 200 });
  });
  const form = await signInForm(box, fetch);

  await user.type(within(form).getByLabelText('Username'), 'admin');
  await user.type(within(form).getByLabelText('Password'), 'whatever');
  await user.click(within(form).getByRole('button', { name: 'Sign in' }));
  expect(await filledAlert(within(form))).toHaveTextContent('The server could not be reached');

  await user.type(within(form).getByLabelText('Password'), 'whatever');
  await user.click(within(form).getByRole('button', { name: 'Sign in' }));
  await waitFor(() => {
    expect(within(form).getByRole('alert')).toHaveTextContent(
      'answer this app does not understand',
    );
  });
});

test('the password is never put in the address or in the browser storage', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const urls: string[] = [];
  box.signOut();
  renderGate(box, (input, init) => {
    urls.push(input);
    return box.fetch(input, init);
  });
  const form = await screen.findByRole('form', { name: 'Sign in' });

  await user.type(within(form).getByLabelText('Username'), 'admin');
  await user.type(within(form).getByLabelText('Password'), 'hunter-two-words');
  await user.click(within(form).getByRole('button', { name: 'Sign in' }));
  await filledAlert(within(form));

  expect(urls.join(' ')).not.toContain('hunter');
  expect(window.location.href).not.toContain('hunter');
  expect(JSON.stringify(Object.entries(localStorage))).not.toContain('hunter');
  expect(JSON.stringify(Object.entries(sessionStorage))).not.toContain('hunter');
});

test('a call that answers 401 puts the sign-in form in place of the app and keeps where the user was going', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/devices/gate';
  const box = createMockControlPlane();
  renderGate(box);
  await screen.findByText('Signed in as Admin');

  box.signOut();
  await user.click(screen.getByRole('button', { name: 'Load devices' }));

  expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
  expect(screen.getByRole('status')).toHaveTextContent('Your session ended. Sign in again.');
  expect(window.location.hash).toBe('#/devices/gate');
  expect(screen.getByLabelText('Username')).toHaveFocus();

  await user.type(screen.getByLabelText('Username'), MOCK_ADMIN_USERNAME);
  await user.type(screen.getByLabelText('Password'), MOCK_ADMIN_PASSWORD);
  await user.keyboard('{Enter}');
  expect(await screen.findByText('Signed in as Admin')).toBeInTheDocument();
  expect(window.location.hash).toBe('#/devices/gate');
});

test('signing out while the session is gone already still shows the form', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderGate(box);
  await screen.findByText('Signed in as Admin');

  box.signOut();
  await user.click(screen.getByRole('button', { name: 'Sign out' }));

  expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
});

test('a sign-out the server did not answer is not shown as done', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path) =>
    method === 'DELETE' && path === 'session' ? new TypeError('Failed to fetch') : undefined,
  );
  renderGate(box, fetch);
  await screen.findByText('Signed in as Admin');

  await user.click(screen.getByRole('button', { name: 'Sign out' }));

  expect(await filledAlert(screen)).toHaveTextContent('The server could not be reached');
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByText('Signed in as Admin')).toBeInTheDocument();
});

test('a new box asks for the first account and checks the password twice', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch, calls } = intercept(box, (method, path, count) => {
    if (path === 'session' && method === 'GET' && count === 1) {
      return Response.json({ state: 'setup', userName: null });
    }
    if (path === 'setup') return Response.json({ state: 'signedIn', userName: 'owner' });
    return undefined;
  });
  renderGate(box, fetch);

  const form = await screen.findByRole('form', { name: 'Create the admin account' });
  expect(within(form).getByLabelText('Username')).toHaveFocus();
  expect(within(form).getByLabelText('Password')).toHaveAttribute('autocomplete', 'new-password');
  expect(within(form).getByLabelText('Repeat the password')).toHaveAttribute(
    'autocomplete',
    'new-password',
  );
  const create = within(form).getByRole('button', { name: 'Create account' });
  await user.type(within(form).getByLabelText('Username'), 'owner');
  await user.type(within(form).getByLabelText('Password'), 'a-long-enough-password');
  await user.type(within(form).getByLabelText('Repeat the password'), 'a-long-enough-passwor');
  expect(create).toBeDisabled();
  expect(within(form).getByText('The two passwords differ.')).toBeInTheDocument();

  await user.type(within(form).getByLabelText('Repeat the password'), 'd');
  expect(within(form).queryByText('The two passwords differ.')).not.toBeInTheDocument();
  await user.click(create);

  expect(await screen.findByText('Signed in as owner')).toBeInTheDocument();
  expect(calls).toContain('POST setup');
});

test('the server refusing the first password shows its reasons', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path, count) => {
    if (path === 'session' && method === 'GET' && count === 1) {
      return Response.json({ state: 'setup', userName: null });
    }
    if (path === 'setup') {
      return problem(422, {
        type: PROBLEM_VALIDATION,
        title: 'The account cannot be made',
        errors: [{ path: 'password', message: 'Use at least 12 characters.' }],
      });
    }
    return undefined;
  });
  renderGate(box, fetch);
  const form = await screen.findByRole('form', { name: 'Create the admin account' });

  await user.type(within(form).getByLabelText('Username'), 'owner');
  await user.type(within(form).getByLabelText('Password'), 'short');
  await user.type(within(form).getByLabelText('Repeat the password'), 'short');
  await user.click(within(form).getByRole('button', { name: 'Create account' }));

  const alert = await filledAlert(within(form));
  expect(alert).toHaveTextContent('Use at least 12 characters.');
  expect(alert).toHaveFocus();
  expect(within(form).getByLabelText('Password')).toHaveValue('');
  expect(within(form).getByLabelText('Repeat the password')).toHaveValue('');
});

test('an account made meanwhile sends the user to the sign-in form', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  box.signOut();
  const { fetch } = intercept(box, (method, path, count) => {
    if (path === 'session' && method === 'GET' && count === 1) {
      return Response.json({ state: 'setup', userName: null });
    }
    if (path === 'setup') return problem(409, { type: PROBLEM_SETUP_DONE });
    return undefined;
  });
  renderGate(box, fetch);
  const form = await screen.findByRole('form', { name: 'Create the admin account' });

  await user.type(within(form).getByLabelText('Username'), 'owner');
  await user.type(within(form).getByLabelText('Password'), 'a-long-enough-password');
  await user.type(within(form).getByLabelText('Repeat the password'), 'a-long-enough-password');
  await user.click(within(form).getByRole('button', { name: 'Create account' }));

  expect(await screen.findByRole('form', { name: 'Sign in' })).toBeInTheDocument();
  expect(screen.getByRole('status')).toHaveTextContent(
    'An account exists already. Sign in with it.',
  );
});

test('the server not answering is told apart from being signed out', async () => {
  renderGate(createMockControlPlane(), () => Promise.reject(new TypeError('Failed to fetch')));

  expect(await filledAlert(screen)).toHaveTextContent('The server could not be reached');
  expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
});

test('an answer the gate cannot use is shown as an error with a way to try again', async () => {
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path) =>
    method === 'GET' && path === 'session'
      ? problem(401, { type: PROBLEM_SESSION_REQUIRED, title: 'Sign in to go on' })
      : undefined,
  );
  renderGate(box, fetch);

  expect(await filledAlert(screen)).toHaveTextContent('Sign in to go on');
});

// ---------- Health ----------

function renderHealth(health: Health | Error, devices = createMockControlPlane()) {
  const client = {
    ...createApiClient({ fetch: devices.fetch }),
    getHealth: () => (health instanceof Error ? Promise.reject(health) : Promise.resolve(health)),
  };
  return render(
    <ApiContext value={client}>
      <HealthIndicator />
    </ApiContext>,
  );
}

test('a healthy box shows one quiet dot and no words', async () => {
  renderHealth({ status: 'ok', alerts: [], storage: null });

  const button = await screen.findByRole('button', { name: 'System health: all good' });
  expect(button.querySelector('[data-tone="success"]')).not.toBeNull();
});

test('one problem shows an amber dot and its reason in words', async () => {
  renderHealth({
    status: 'warning',
    alerts: [
      {
        kind: 'retention-target-not-met',
        severity: 'warning',
        message: 'Only 12 days fit.',
        cameraId: null,
        since: '2026-10-13T08:00:00.000Z',
      },
    ],
    storage: null,
  });

  const button = await screen.findByRole('button', { name: 'System health: Only 12 days fit.' });
  expect(button).toHaveTextContent('Only 12 days fit.');
  expect(button.querySelector('[data-tone="warning"]')).not.toBeNull();
});

test('several problems are counted on the button and listed, by camera name, when it is opened', async () => {
  const user = userEvent.setup();
  renderHealth({
    status: 'error',
    alerts: [
      {
        kind: 'camera-not-recorded',
        severity: 'error',
        message: 'The main stream stopped.',
        cameraId: 'gate',
        since: '2026-10-13T08:00:00.000Z',
      },
      {
        kind: 'disk-too-slow',
        severity: 'warning',
        message: 'Footage was dropped.',
        cameraId: 'yard',
        since: '2026-10-13T08:00:00.000Z',
      },
      {
        kind: 'media-core-unreachable',
        severity: 'error',
        message: 'The recorder does not answer.',
        cameraId: null,
        since: '2026-10-13T08:00:00.000Z',
      },
    ],
    storage: {
      limitBytes: 900e9,
      usedBytes: 450e9,
      filesystemBytes: 1e12,
      reachDays: 12.4,
      totalDays: 30,
    },
  });

  const button = await screen.findByRole('button', { name: 'System health: 3 problems' });
  expect(button.querySelector('[data-tone="danger"]')).not.toBeNull();
  expect(button).toHaveAttribute('aria-expanded', 'false');
  await user.click(button);

  const panel = await screen.findByRole('region', { name: 'System health' });
  expect(button).toHaveAttribute('aria-expanded', 'true');
  await waitFor(() => {
    expect(
      within(panel)
        .getAllByRole('listitem')
        .map((item) => item.textContent),
    ).toEqual([
      'Gate: The main stream stopped.',
      'Yard: Footage was dropped.',
      'The recorder does not answer.',
    ]);
  });
  expect(within(panel).getByText('450 GB of 900 GB used')).toBeInTheDocument();
  expect(within(panel).getByText('About 12 days fit; 30 are asked for.')).toBeInTheDocument();

  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('region', { name: 'System health' })).not.toBeInTheDocument();
  });
  expect(button).toHaveFocus();
});

test('the details close on a click elsewhere', async () => {
  const user = userEvent.setup();
  renderHealth({ status: 'ok', alerts: [], storage: null });

  await user.click(await screen.findByRole('button', { name: /System health/ }));
  expect(screen.getByRole('region', { name: 'System health' })).toBeInTheDocument();
  await user.click(document.body);

  expect(screen.queryByRole('region', { name: 'System health' })).not.toBeInTheDocument();
});

test('when health cannot be read the indicator says so without throwing', async () => {
  renderHealth(new Error('boom'));

  expect(await screen.findByRole('button', { name: 'System health: unknown' })).toBeInTheDocument();
});

test('health is asked again on a timer and the timer stops with the indicator', async () => {
  vi.useFakeTimers();
  try {
    let asked = 0;
    const client = {
      ...createApiClient({ fetch: createMockControlPlane().fetch }),
      getHealth: () => {
        asked += 1;
        return Promise.resolve<Health>({ status: 'ok', alerts: [], storage: null });
      },
    };
    const view = render(
      <ApiContext value={client}>
        <HealthIndicator pollMs={1000} />
      </ApiContext>,
    );
    expect(asked).toBe(1);
    await vi.advanceTimersByTimeAsync(2500);
    expect(asked).toBe(3);
    view.unmount();
    await vi.advanceTimersByTimeAsync(5000);
    expect(asked).toBe(3);
  } finally {
    vi.useRealTimers();
  }
});

// ---------- The user menu ----------

test('the user menu signs out, by keyboard, and closes on Escape', async () => {
  const user = userEvent.setup();
  let signedOut = 0;
  render(
    <UserMenu
      userName="Admin"
      onSignOut={() => {
        signedOut += 1;
      }}
    />,
  );

  const avatar = screen.getByRole('button', { name: 'Signed in as Admin' });
  expect(avatar).toHaveAttribute('aria-haspopup', 'menu');
  expect(avatar).toHaveAttribute('aria-expanded', 'false');
  await user.click(avatar);
  expect(screen.getByRole('menuitem', { name: 'Sign out' })).toHaveFocus();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  expect(avatar).toHaveFocus();

  await user.keyboard('{Enter}');
  await user.keyboard('{Enter}');
  expect(signedOut).toBe(1);
});
