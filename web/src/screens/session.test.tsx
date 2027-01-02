import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { App } from '../App';
import { GENERIC_HEALTH_LABEL, HEALTH_LABELS, healthLabel } from './healthLabels';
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
  ALERT_KINDS,
  PROBLEM_SESSION_REQUIRED,
  PROBLEM_SETUP_CODE_REFUSED,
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

/**
 * Fake timers that move only when the test moves them. With `shouldAdvanceTime` the wall clock
 * moved them too, so on a busy machine a second's stall between two steps fired a retry or ended a
 * wait early and the step after it failed. Testing Library knows fake timers by a `jest` global:
 * given one, its waits and the act() drain after each step advance the fake clock themselves
 * instead of waiting on a timer that never fires. The returned function puts real timers back.
 */
function manualTimers(): () => void {
  vi.useFakeTimers();
  const global = globalThis as { jest?: unknown };
  global.jest = {
    advanceTimersByTime: (ms: number) => {
      vi.advanceTimersByTime(ms);
    },
  };
  return () => {
    delete global.jest;
    vi.useRealTimers();
  };
}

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

  await waitFor(() => expect(within(form).getByLabelText('Username')).toHaveFocus());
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
  await waitFor(() => expect(alert).toHaveFocus());
  expect(within(form).getByLabelText('Username')).toHaveValue(MOCK_ADMIN_USERNAME);
  expect(within(form).getByLabelText('Password')).toHaveValue('');
});

test('the right password opens the app, by keyboard alone', async () => {
  const user = userEvent.setup();
  const form = await signInForm(createMockControlPlane());

  await user.keyboard(MOCK_ADMIN_USERNAME);
  await user.tab();
  await waitFor(() => expect(within(form).getByLabelText('Password')).toHaveFocus());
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
  expect(alert).toHaveTextContent('Too many attempts. Try again in about 90 seconds.');
  await waitFor(() => expect(alert).toHaveFocus());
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

  expect(await filledAlert(within(form))).toHaveTextContent('Too many attempts. Try again later.');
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
  expect(await filledAlert(within(form))).toHaveTextContent("Can't reach Bullseye");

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
  await waitFor(() => expect(screen.getByLabelText('Username')).toHaveFocus());

  await user.type(screen.getByLabelText('Username'), MOCK_ADMIN_USERNAME);
  await user.type(screen.getByLabelText('Password'), MOCK_ADMIN_PASSWORD);
  await user.keyboard('{Enter}');
  expect(await screen.findByText('Signed in as Admin')).toBeInTheDocument();
  expect(window.location.hash).toBe('#/devices/gate');
});

/** A gate whose devices call answers 401, and whose later session questions `session` answers (after the first). */
function gateWith401(session: (asked: number) => Response | Error | undefined) {
  const box = createMockControlPlane();
  const { fetch, calls } = intercept(box, (method, path, count) => {
    if (method === 'GET' && path === 'devices') {
      return problem(401, { type: PROBLEM_SESSION_REQUIRED, title: 'Sign in to go on' });
    }
    if (method === 'GET' && path === 'session' && count > 1) return session(count - 1);
    return undefined;
  });
  renderGate(box, fetch);
  return { calls, asked: () => calls.filter((call) => call === 'GET session').length - 1 };
}

const signedOut = () => Response.json({ state: 'signedOut', userName: null });

test('a 401 while the server still says signed in keeps the user in the app', async () => {
  const user = userEvent.setup();
  const { asked } = gateWith401(() => undefined);
  await screen.findByText('Signed in as Admin');

  await user.click(screen.getByRole('button', { name: 'Load devices' }));

  await waitFor(() => {
    expect(asked()).toBe(1);
  });
  expect(screen.getByText('Signed in as Admin')).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Sign in' })).not.toBeInTheDocument();
});

test('a 401 when the session cannot be asked keeps the app and asks again with a growing wait', async () => {
  const realTimers = manualTimers();
  try {
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    const { asked } = gateWith401((count) =>
      count < 3 ? new TypeError('Failed to fetch') : undefined,
    );
    await screen.findByText('Signed in as Admin');

    await user.click(screen.getByRole('button', { name: 'Load devices' }));
    await waitFor(() => {
      expect(asked()).toBe(1);
    });
    expect(screen.getByText('Signed in as Admin')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();

    await vi.advanceTimersByTimeAsync(1_000);
    expect(asked()).toBe(2);
    await vi.advanceTimersByTimeAsync(1_000);
    expect(asked()).toBe(2);
    await vi.advanceTimersByTimeAsync(1_000);
    expect(asked()).toBe(3);

    expect(screen.getByText('Signed in as Admin')).toBeInTheDocument();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(asked()).toBe(3);
  } finally {
    realTimers();
  }
});

test('coming back online asks at once, and only a plain signed out shows the sign-in form', async () => {
  const user = userEvent.setup();
  const { asked } = gateWith401((count) =>
    count === 1 ? new TypeError('Failed to fetch') : signedOut(),
  );
  await screen.findByText('Signed in as Admin');

  await user.click(screen.getByRole('button', { name: 'Load devices' }));
  await waitFor(() => {
    expect(asked()).toBe(1);
  });
  expect(screen.getByText('Signed in as Admin')).toBeInTheDocument();

  window.dispatchEvent(new Event('online'));

  expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
  expect(screen.getByRole('status')).toHaveTextContent('Your session ended. Sign in again.');
  expect(asked()).toBe(2);
});

test('the page coming into view asks again at once', async () => {
  const user = userEvent.setup();
  const { asked } = gateWith401((count) =>
    count === 1 ? new TypeError('Failed to fetch') : undefined,
  );
  await screen.findByText('Signed in as Admin');
  await user.click(screen.getByRole('button', { name: 'Load devices' }));
  await waitFor(() => {
    expect(asked()).toBe(1);
  });

  const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
  try {
    document.dispatchEvent(new Event('visibilitychange'));
    await waitFor(() => {
      expect(asked()).toBe(2);
    });
  } finally {
    visibility.mockRestore();
  }
  expect(screen.getByText('Signed in as Admin')).toBeInTheDocument();

  // Settled: another coming back asks nothing.
  document.dispatchEvent(new Event('visibilitychange'));
  window.dispatchEvent(new Event('online'));
  expect(asked()).toBe(2);
});

test('a server error while asking is no sign-out either', async () => {
  const user = userEvent.setup();
  const { asked } = gateWith401((count) =>
    count === 1 ? problem(503, { title: 'Busy' }) : undefined,
  );
  await screen.findByText('Signed in as Admin');
  await user.click(screen.getByRole('button', { name: 'Load devices' }));
  await waitFor(() => {
    expect(asked()).toBe(1);
  });

  expect(screen.getByText('Signed in as Admin')).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Sign in' })).not.toBeInTheDocument();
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

  // The box not answering is the calm connection state (patterns/feedback.md, Connection).
  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Try now' }));
  expect(await screen.findByText('Signed in as Admin')).toBeInTheDocument();
});

test('a new box asks for the setup code and the first account and checks the password twice', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const sent: unknown[] = [];
  const { fetch, calls } = intercept(box, (method, path, count) => {
    if (path === 'session' && method === 'GET' && count === 1) {
      return Response.json({ state: 'setup', userName: null });
    }
    if (path === 'setup') return Response.json({ state: 'signedIn', userName: 'owner' });
    return undefined;
  });
  const keep: Fetch = (input, init) => {
    if (input.endsWith('setup') && typeof init?.body === 'string') sent.push(JSON.parse(init.body));
    return fetch(input, init);
  };
  renderGate(box, keep);

  const form = await screen.findByRole('form', { name: 'Create the admin account' });
  const code = within(form).getByLabelText('Setup code');
  await waitFor(() => expect(code).toHaveFocus());
  expect(code).toHaveAttribute('autocomplete', 'one-time-code');
  expect(code).toHaveAccessibleDescription(/docker logs/);
  expect(code).toHaveAccessibleDescription(/First-run setup code/);
  await user.type(code, 'abcd-efgh-jkmn');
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
  expect(sent).toEqual([
    { username: 'owner', password: 'a-long-enough-password', setupCode: 'abcd-efgh-jkmn' },
  ]);
});

test('a refused setup code is said under its field, which keeps it and takes the focus', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path, count) => {
    if (path === 'session' && method === 'GET' && count === 1) {
      return Response.json({ state: 'setup', userName: null });
    }
    if (path === 'setup') {
      return problem(422, {
        type: PROBLEM_SETUP_CODE_REFUSED,
        title: 'The setup code is missing or wrong',
        errors: [{ path: 'setupCode', message: 'This is not the setup code.' }],
      });
    }
    return undefined;
  });
  renderGate(box, fetch);
  const form = await screen.findByRole('form', { name: 'Create the admin account' });
  const code = within(form).getByLabelText('Setup code');

  await user.type(code, 'WRONG-CODE');
  await user.type(within(form).getByLabelText('Username'), 'owner');
  await user.type(within(form).getByLabelText('Password'), 'a-long-enough-password');
  await user.type(within(form).getByLabelText('Repeat the password'), 'a-long-enough-password');
  await user.click(within(form).getByRole('button', { name: 'Create account' }));

  await waitFor(() => expect(code).toHaveFocus());
  expect(code).toHaveAttribute('aria-invalid', 'true');
  expect(code).toHaveAccessibleDescription(
    'This is not the setup code the server printed to its log. A restart makes a new one.',
  );
  expect(code).toHaveValue('WRONG-CODE');
  expect(within(form).getByLabelText('Password')).toHaveValue('');

  await user.type(code, 'X');
  expect(code).not.toHaveAttribute('aria-invalid');
  expect(code).toHaveAccessibleDescription(/docker logs/);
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

  await user.type(within(form).getByLabelText('Setup code'), 'ABCD-EFGH-JKMN');
  await user.type(within(form).getByLabelText('Username'), 'owner');
  await user.type(within(form).getByLabelText('Password'), 'short');
  await user.type(within(form).getByLabelText('Repeat the password'), 'short');
  await user.click(within(form).getByRole('button', { name: 'Create account' }));

  const alert = await filledAlert(within(form));
  expect(alert).toHaveTextContent('Use at least 12 characters.');
  await waitFor(() => expect(alert).toHaveFocus());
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

  await user.type(within(form).getByLabelText('Setup code'), 'ABCD-EFGH-JKMN');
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

  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Try now' })).toBeInTheDocument();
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

test('a camera that dropped is named beside the dot, and several are counted', async () => {
  const dropped = (kind: string, cameraId: string, severity: 'warning' | 'error') => ({
    kind,
    severity,
    message: 'Stopped sending video.',
    cameraId,
    since: '2026-10-13T08:00:00.000Z',
  });
  const mock = createMockControlPlane();
  const devices = await createApiClient({ fetch: mock.fetch }).listDevices();
  const [first, second] = devices;
  if (first === undefined || second === undefined) throw new Error('The mock lists no cameras.');
  const withDevices = (health: Health) => ({
    ...createApiClient({ fetch: mock.fetch }),
    getHealth: () => Promise.resolve(health),
    listDevices: () => Promise.resolve([{ ...first, name: 'Dune' }, second]),
  });

  const one = render(
    <ApiContext
      value={withDevices({
        status: 'warning',
        alerts: [dropped('camera-reconnecting', first.id, 'warning')],
        storage: null,
      })}
    >
      <HealthIndicator />
    </ApiContext>,
  );
  expect(
    await screen.findByRole('button', { name: 'System health: Dune: reconnecting' }),
  ).toBeInTheDocument();
  one.unmount();

  render(
    <ApiContext
      value={withDevices({
        status: 'error',
        alerts: [
          dropped('camera-offline', first.id, 'error'),
          dropped('camera-offline', second.id, 'error'),
        ],
        storage: null,
      })}
    >
      <HealthIndicator />
    </ApiContext>,
  );
  expect(
    await screen.findByRole('button', { name: 'System health: 2 cameras offline' }),
  ).toBeInTheDocument();
});

test('a camera renamed while it is offline is called by its new name in the top bar and the details', async () => {
  const user = userEvent.setup();
  const mock = createMockControlPlane();
  const [first] = await createApiClient({ fetch: mock.fetch }).listDevices();
  if (first === undefined) throw new Error('The mock lists no cameras.');
  // The alert stays up the whole time; only the camera's name changes on the server.
  let name = 'Old name';
  const client = {
    ...createApiClient({ fetch: mock.fetch }),
    getHealth: () =>
      Promise.resolve<Health>({
        status: 'error',
        alerts: [
          {
            kind: 'camera-offline',
            severity: 'error',
            message: 'Stopped sending video.',
            cameraId: first.id,
            since: '2026-10-13T08:00:00.000Z',
          },
        ],
        storage: null,
      }),
    listDevices: () => Promise.resolve([{ ...first, name }]),
  };
  render(
    <ApiContext value={client}>
      <HealthIndicator pollMs={50} />
    </ApiContext>,
  );
  expect(
    await screen.findByRole('button', { name: 'System health: Old name: offline' }),
  ).toBeInTheDocument();

  name = 'New name';

  const button = await screen.findByRole('button', { name: 'System health: New name: offline' });
  await user.click(button);
  expect(
    within(screen.getByRole('region', { name: 'System health' })).getByText(
      `New name: ${healthLabel('camera-offline')}`,
    ),
  ).toBeInTheDocument();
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

  const button = await screen.findByRole('button', {
    name: 'System health: Not enough space for the days asked',
  });
  expect(button).toHaveTextContent('Not enough space for the days asked');
  expect(button).not.toHaveTextContent('Only 12 days fit.');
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
        kind: 'a-kind-from-a-newer-server',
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
      limitedByFreeSpace: false,
      strategy: 'days',
      streams: [],
      deletedCameras: [],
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
        .map((item) => [...item.children].map((part) => part.textContent)),
    ).toEqual([
      ['Gate: A camera is not recorded', 'The main stream stopped.'],
      ['Yard: Needs attention', 'Footage was dropped.'],
      ['Recorder not answering', 'The recorder does not answer.'],
    ]);
  });
  expect(within(panel).getByText('450 GB of 900 GB used')).toBeInTheDocument();
  expect(within(panel).getByText('About 12 days fit; 30 are asked for.')).toBeInTheDocument();

  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('region', { name: 'System health' })).not.toBeInTheDocument();
  });
  await waitFor(() => expect(button).toHaveFocus());
});

test('the health details label a limit capped by free space', async () => {
  const user = userEvent.setup();
  renderHealth({
    status: 'ok',
    alerts: [],
    storage: {
      limitBytes: 500e9,
      usedBytes: 450e9,
      filesystemBytes: 500e9,
      reachDays: 40,
      totalDays: 30,
      limitedByFreeSpace: true,
      strategy: 'days',
      streams: [],
      deletedCameras: [],
    },
  });

  await user.click(await screen.findByRole('button', { name: /System health/ }));
  const panel = await screen.findByRole('region', { name: 'System health' });
  expect(
    within(panel).getByText('450 GB of 500 GB used (limited by free space)'),
  ).toBeInTheDocument();
});

test('the health details write a terabyte volume in TB, as the Storage page does', async () => {
  const user = userEvent.setup();
  renderHealth({
    status: 'ok',
    alerts: [],
    storage: {
      limitBytes: 3.6e12,
      usedBytes: 1.2e12,
      filesystemBytes: 4e12,
      reachDays: 41,
      totalDays: 30,
      limitedByFreeSpace: false,
      strategy: 'space',
      streams: [],
      deletedCameras: [],
    },
  });

  await user.click(await screen.findByRole('button', { name: /System health/ }));
  const panel = await screen.findByRole('region', { name: 'System health' });
  expect(within(panel).getByText('1.2 TB of 3.6 TB used')).toBeInTheDocument();
});

test('the details close on a click elsewhere', async () => {
  const user = userEvent.setup();
  renderHealth({ status: 'ok', alerts: [], storage: null });

  await user.click(await screen.findByRole('button', { name: /System health/ }));
  expect(screen.getByRole('region', { name: 'System health' })).toBeInTheDocument();
  await user.click(document.body);

  await waitFor(() =>
    expect(screen.queryByRole('region', { name: 'System health' })).not.toBeInTheDocument(),
  );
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
      ownPassword={{
        late: null,
        forget: () => undefined,
        formOpened: () => () => undefined,
        send: () => () => undefined,
      }}
    />,
  );

  const avatar = screen.getByRole('button', { name: 'Signed in as Admin' });
  expect(avatar).toHaveAttribute('aria-haspopup', 'menu');
  expect(avatar).toHaveAttribute('aria-expanded', 'false');
  await user.click(avatar);
  await waitFor(() => expect(screen.getByRole('menuitem', { name: 'Preferences' })).toHaveFocus());
  await user.keyboard('{Escape}');
  await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
  await waitFor(() => expect(avatar).toHaveFocus());

  await user.keyboard('{Enter}');
  // Preferences, Change password, then Sign out.
  await user.tab();
  await user.tab();
  await user.keyboard('{Enter}');
  expect(signedOut).toBe(1);
});

// ---------- Fix round 1 ----------

const HOSTILE = '<b>x</b><img src=x onerror="alert(1)">';

test('every alert kind the contract names has a short label, and an unknown one a generic label', () => {
  expect(Object.keys(HEALTH_LABELS).toSorted()).toEqual([...ALERT_KINDS].toSorted());
  for (const kind of ALERT_KINDS) expect(healthLabel(kind)).not.toBe(GENERIC_HEALTH_LABEL);
  expect(healthLabel('media-core-unreachable')).toBe('Recorder not answering');
  expect(healthLabel('from-the-future')).toBe('Needs attention');
});

test('a health message with markup in it is shown as text', async () => {
  const user = userEvent.setup();
  renderHealth({
    status: 'warning',
    alerts: [
      {
        kind: 'camera-not-recorded',
        severity: 'warning',
        message: HOSTILE,
        cameraId: null,
        since: '2026-10-13T08:00:00.000Z',
      },
    ],
    storage: null,
  });

  await user.click(await screen.findByRole('button', { name: /System health/ }));

  const panel = screen.getByRole('region', { name: 'System health' });
  expect(within(panel).getByText(HOSTILE)).toBeInTheDocument();
  expect(document.querySelector('b, img')).toBeNull();
});

test('a validation message with markup in it is shown as text', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path, count) => {
    if (path === 'session' && method === 'GET' && count === 1) {
      return Response.json({ state: 'setup', userName: null });
    }
    if (path === 'setup') {
      return problem(422, {
        type: PROBLEM_VALIDATION,
        title: 'Refused',
        errors: [{ path: 'password', message: HOSTILE }],
      });
    }
    return undefined;
  });
  renderGate(box, fetch);
  const form = await screen.findByRole('form', { name: 'Create the admin account' });
  await user.type(within(form).getByLabelText('Setup code'), 'ABCD-EFGH-JKMN');
  await user.type(within(form).getByLabelText('Username'), 'owner');
  await user.type(within(form).getByLabelText('Password'), 'abc');
  await user.type(within(form).getByLabelText('Repeat the password'), 'abc');
  await user.click(within(form).getByRole('button', { name: 'Create account' }));

  expect(await filledAlert(within(form))).toHaveTextContent(HOSTILE);
  expect(document.querySelector('b, img')).toBeNull();
});

async function refuseWith429(headers: Record<string, string>) {
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path) =>
    method === 'POST' && path === 'session'
      ? problem(429, { type: PROBLEM_TOO_MANY_ATTEMPTS }, headers)
      : undefined,
  );
  const form = await signInForm(box, fetch);
  await user.type(within(form).getByLabelText('Username'), 'admin');
  await user.type(within(form).getByLabelText('Password'), 'whatever');
  await user.click(within(form).getByRole('button', { name: 'Sign in' }));
  await filledAlert(within(form));
  return form;
}

test('after a 429 the button stays off for the wait and then comes back', async () => {
  const realTimers = manualTimers();
  try {
    const form = await refuseWith429({ 'Retry-After': '30' });
    const button = within(form).getByRole('button', { name: 'Sign in' });

    expect(button).toBeDisabled();
    await vi.advanceTimersByTimeAsync(29_000);
    expect(button).toBeDisabled();
    await vi.advanceTimersByTimeAsync(1_500);
    await waitFor(() => {
      expect(button).toBeEnabled();
    });
  } finally {
    realTimers();
  }
});

test('a 429 without a wait does not keep the button off', async () => {
  const realTimers = manualTimers();
  try {
    const form = await refuseWith429({});
    expect(within(form).getByRole('button', { name: 'Sign in' })).toBeEnabled();
    expect(form).toHaveTextContent('Try again later.');
  } finally {
    realTimers();
  }
});

test('the wait timer is cleared when the form goes away', async () => {
  const realTimers = manualTimers();
  try {
    await refuseWith429({ 'Retry-After': '600' });
    const before = vi.getTimerCount();
    cleanup();
    expect(vi.getTimerCount()).toBeLessThan(before);
  } finally {
    realTimers();
  }
});

test('the first tab stop of the shell is a skip link that moves the focus to the content', async () => {
  const user = userEvent.setup();
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <App />
    </ApiContext>,
  );

  await user.tab();
  await waitFor(() => expect(screen.getByRole('link', { name: 'Skip to content' })).toHaveFocus());
  await user.keyboard('{Enter}');

  await waitFor(() => expect(screen.getByRole('main')).toHaveFocus());
  expect(window.location.hash).not.toContain('main');
});

test('the account menu closes when the focus leaves it', async () => {
  const user = userEvent.setup();
  render(
    <>
      <UserMenu
        userName="Admin"
        onSignOut={() => undefined}
        ownPassword={{
          late: null,
          forget: () => undefined,
          formOpened: () => () => undefined,
          send: () => () => undefined,
        }}
      />
      <button type="button">After</button>
    </>,
  );

  await user.click(screen.getByRole('button', { name: 'Signed in as Admin' }));
  expect(screen.getByRole('menu')).toBeInTheDocument();
  // Past the three items of the menu.
  await user.tab();
  await user.tab();
  await user.tab();

  await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
  await waitFor(() => expect(screen.getByRole('button', { name: 'After' })).toHaveFocus());
});

test('the health details close when the focus leaves them', async () => {
  const user = userEvent.setup();
  const client = {
    ...createApiClient({ fetch: createMockControlPlane().fetch }),
    getHealth: () => Promise.resolve<Health>({ status: 'ok', alerts: [], storage: null }),
  };
  render(
    <ApiContext value={client}>
      <HealthIndicator />
      <button type="button">After</button>
    </ApiContext>,
  );

  await user.click(await screen.findByRole('button', { name: /System health/ }));
  expect(screen.getByRole('region', { name: 'System health' })).toBeInTheDocument();
  await user.tab();

  await waitFor(() =>
    expect(screen.queryByRole('region', { name: 'System health' })).not.toBeInTheDocument(),
  );
  await waitFor(() => expect(screen.getByRole('button', { name: 'After' })).toHaveFocus());
});

test('the reason the Create button is off is announced', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path, count) =>
    path === 'session' && method === 'GET' && count === 1
      ? Response.json({ state: 'setup', userName: null })
      : undefined,
  );
  renderGate(box, fetch);
  const form = await screen.findByRole('form', { name: 'Create the admin account' });
  const hint = () => within(within(form).getByTestId('create-hint')).getByRole('status');

  await user.type(within(form).getByLabelText('Username'), 'owner');
  await waitFor(() => {
    expect(hint()).toHaveTextContent(
      'Create account is unavailable. Fill in the setup code, the user name and both password fields.',
    );
  });

  await user.type(within(form).getByLabelText('Setup code'), 'ABCD-EFGH-JKMN');
  await user.type(within(form).getByLabelText('Password'), 'abc');
  await user.type(within(form).getByLabelText('Repeat the password'), 'abd');
  await waitFor(() => {
    expect(hint()).toHaveTextContent('The two passwords differ.');
  });

  await user.clear(within(form).getByLabelText('Repeat the password'));
  await user.type(within(form).getByLabelText('Repeat the password'), 'abc');
  await waitFor(() => {
    expect(hint()).toBeEmptyDOMElement();
  });
});

const REPOSITORY = 'https://github.com/Homosanians/bullseye';

test('the sign-in page links to the repository, with no commit and no version asked for', async () => {
  const box = createMockControlPlane();
  await signInForm(box);

  expect(screen.getByRole('link', { name: 'Source code' })).toHaveAttribute('href', REPOSITORY);
  expect(screen.getByText('Licensed under AGPL-3.0-or-later')).toBeVisible();
});

test('the sign-in page never links to a commit, even if the answer names one', async () => {
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path) =>
    method === 'GET' && path === 'session'
      ? Response.json({
          state: 'signedOut',
          userName: null,
          me: null,
          version: '0.0.0-lan+deadbee1',
        })
      : undefined,
  );
  renderGate(box, fetch);

  await screen.findByRole('form', { name: 'Sign in' });
  expect(screen.getByRole('link', { name: 'Source code' })).toHaveAttribute('href', REPOSITORY);
});

test('the first-run page links to the repository too', async () => {
  const box = createMockControlPlane();
  const { fetch } = intercept(box, (method, path) =>
    method === 'GET' && path === 'session'
      ? Response.json({ state: 'setup', userName: null, me: null })
      : undefined,
  );
  renderGate(box, fetch);

  expect(await screen.findByRole('heading', { name: 'Create the admin account' })).toBeVisible();
  expect(screen.getByRole('link', { name: 'Source code' })).toHaveAttribute('href', REPOSITORY);
});
