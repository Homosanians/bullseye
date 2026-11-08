import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import { MeContext } from '../api/permissions';
import { sessionLost } from '../api/sessionLost';
import type { Session } from '../api/types';
import { Button } from '../components/Button';
import { ChangePassword } from './ChangePassword';
import { describeError } from './errors';
import { ErrorAlert } from './ErrorAlert';
import styles from './screens.module.css';
import { SignIn } from './SignIn';

type State =
  | { kind: 'asking' }
  | { kind: 'failed'; text: string }
  | { kind: 'known'; session: Session; notice: string | null };

export interface SessionGateProps {
  /** The app, for a signed-in user. `signOut` ends the session and shows the sign-in form. */
  children: (session: Session, signOut: () => void) => ReactNode;
}

function failed(error: unknown): State {
  const message = describeError(error);
  return { kind: 'failed', text: [message.title, message.detail].filter(Boolean).join('. ') };
}

/**
 * Stands between the page and the app: nothing of the app is rendered, and none of its calls
 * are made, until the server says who is signed in. A new box gets the first-run form.
 *
 * The address is left alone when the session ends, so signing in again returns to where the
 * user was going.
 */
export function SessionGate({ children }: SessionGateProps) {
  const api = useApi();
  const [state, setState] = useState<State>({ kind: 'asking' });
  const asking = useRef(false);
  const load = useCallback(
    (notice: string | null) => {
      api.getSession().then(
        (session) => {
          setState({ kind: 'known', session, notice });
        },
        (error: unknown) => {
          setState(failed(error));
        },
      );
    },
    [api],
  );

  const ask = useCallback(
    (notice: string | null = null) => {
      setState({ kind: 'asking' });
      load(notice);
    },
    [load],
  );

  useEffect(() => {
    load(null);
  }, [load]);

  // A call somewhere in the app answered 401: the session is gone, whatever this component believed.
  useEffect(
    () =>
      sessionLost.subscribe(() => {
        // The question below can itself be answered 401, which raises this again: one at a time.
        if (asking.current) return;
        asking.current = true;
        // A 403 "change your password first" leaves the session alive: ask who is signed in, and a user who must
        // change the password gets that screen. Anything else is a session that ended.
        const ended = () => {
          setState((current) =>
            current.kind === 'known' && current.session.state === 'signedIn'
              ? {
                  kind: 'known',
                  session: { state: 'signedOut', userName: null, me: null },
                  notice: 'Your session ended. Sign in again.',
                }
              : current,
          );
        };
        api.getSession().then(
          (session) => {
            asking.current = false;
            if (session.state === 'signedIn' && session.me?.mustChangePassword) {
              setState({ kind: 'known', session, notice: null });
            } else ended();
          },
          () => {
            asking.current = false;
            ended();
          },
        );
      }),
    [api],
  );

  const signOut = useCallback(() => {
    api.signOut().then(
      () => {
        ask();
      },
      (error: unknown) => {
        // Already signed out is the goal; any other failure leaves the session alive on the server.
        if (error instanceof ApiError && error.status === 401) ask();
        else setState(failed(error));
      },
    );
  }, [api, ask]);

  if (state.kind === 'asking') {
    // Nothing while the session is asked for (README rule 24): the app comes with the answer.
    return <div className={styles.gateMessage} aria-busy="true" />;
  }
  if (state.kind === 'failed') {
    return (
      <div className={styles.gate}>
        <ErrorAlert className={styles.signInAlert}>{state.text}</ErrorAlert>
        <Button
          variant="primary"
          onClick={() => {
            ask();
          }}
        >
          Try again
        </Button>
      </div>
    );
  }
  if (state.session.state !== 'signedIn') {
    const firstRun = state.session.state === 'setup';
    return (
      <SignIn
        key={firstRun ? 'setup' : 'sign-in'}
        firstRun={firstRun}
        notice={state.notice}
        onSignedIn={(session) => {
          setState({ kind: 'known', session, notice: null });
        }}
        onSetupDone={() => {
          ask('An account exists already. Sign in with it.');
        }}
      />
    );
  }
  // The server refuses everything but the session until the password is changed, so nothing of the app is shown.
  if (state.session.me?.mustChangePassword) {
    return (
      <MeContext value={null}>
        <div className={styles.gate}>
          <div className={styles.signIn}>
            <h1 className={styles.signInTitle}>Change your password</h1>
            <p className={styles.signInHelp}>
              You need a new password before you go on. Choose one only you know.
            </p>
            <ChangePassword
              forced
              onDone={() => {
                ask();
              }}
            />
            <Button variant="text" className={styles.forcedSignOut} onClick={signOut}>
              Sign out
            </Button>
          </div>
        </div>
      </MeContext>
    );
  }
  return <>{children(state.session, signOut)}</>;
}
