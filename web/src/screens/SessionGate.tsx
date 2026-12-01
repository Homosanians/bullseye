import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import { MeContext } from '../api/permissions';
import { sessionLost } from '../api/sessionLost';
import type { Session } from '../api/types';
import { Button } from '../components/Button';
import { ErrorBlock } from '../components/ErrorBlock';
import { LoadFailure } from '../components/LoadFailure';
import { ChangePassword } from './ChangePassword';
import { describeError } from './errors';
import styles from './screens.module.css';
import { SignIn } from './SignIn';

/** The first wait before the session is asked again after no answer; it doubles up to the last. */
const FIRST_RETRY_MS = 1_000;
const LAST_RETRY_MS = 30_000;

type State =
  | { kind: 'asking' }
  | { kind: 'failed'; error: unknown }
  | { kind: 'known'; session: Session; notice: string | null };

export interface SessionGateProps {
  /** The app, for a signed-in user. `signOut` ends the session and shows the sign-in form. */
  children: (session: Session, signOut: () => void) => ReactNode;
}

function failed(error: unknown): State {
  return { kind: 'failed', error };
}

/**
 * What the start screen says under its title for a real answer of the box: what the box said in
 * its own words when it gave any (never the bare "The server answered 404" that stands in for
 * none), and the status, muted.
 */
function startupDetail(t: TFunction, error: unknown): string {
  const message = describeError(error);
  if (!(error instanceof ApiError)) return message.title;
  const said =
    message.title === `The server answered ${String(error.status)}` ? null : message.title;
  const status = t('startup.status', { status: error.status });
  return said === null ? status : `${said}. ${status}`;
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
  const { t } = useTranslation('core');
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

  // A call somewhere in the app answered 401 (or 403 "change your password first"). That alone does not say the session
  // ended: a phone that just woke may not reach the box yet. The server is asked who is signed in, and only its plain
  // "signed out" shows the sign-in form. No answer is asked again, sooner when the device comes back online or into view;
  // meanwhile the app stays as it was.
  useEffect(() => {
    let stopped = false;
    let inFlight = false;
    let timer: ReturnType<typeof setTimeout> | null = null;
    let delay = FIRST_RETRY_MS;
    const clearTimer = () => {
      if (timer !== null) clearTimeout(timer);
      timer = null;
    };
    const stopListening = () => {
      window.removeEventListener('online', askNow);
      document.removeEventListener('visibilitychange', onVisible);
    };
    const settle = (session: Session) => {
      asking.current = false;
      clearTimer();
      stopListening();
      delay = FIRST_RETRY_MS;
      if (session.state === 'signedOut') {
        setState((current) =>
          current.kind === 'known' && current.session.state === 'signedIn'
            ? { kind: 'known', session, notice: 'Your session ended. Sign in again.' }
            : current,
        );
      } else if (session.state === 'signedIn' && !session.me?.mustChangePassword) {
        // Still signed in: keep what is shown, unless it is someone else now.
        setState((current) =>
          current.kind === 'known' &&
          current.session.state === 'signedIn' &&
          current.session.userName === session.userName
            ? current
            : { kind: 'known', session, notice: null },
        );
        // The session is good: what closed when it seemed lost (the events socket) opens again.
        sessionLost.restored();
      } else setState({ kind: 'known', session, notice: null });
    };
    function askNow() {
      if (stopped || inFlight) return;
      clearTimer();
      inFlight = true;
      api.getSession().then(
        (session) => {
          inFlight = false;
          if (!stopped) settle(session);
        },
        () => {
          inFlight = false;
          if (stopped) return;
          timer = setTimeout(askNow, delay);
          delay = Math.min(delay * 2, LAST_RETRY_MS);
        },
      );
    }
    function onVisible() {
      if (document.visibilityState === 'visible') askNow();
    }
    const unsubscribe = sessionLost.subscribe(() => {
      // The question can itself be answered 401, which raises this again: one at a time.
      if (asking.current) return;
      asking.current = true;
      window.addEventListener('online', askNow);
      document.addEventListener('visibilitychange', onVisible);
      askNow();
    });
    return () => {
      stopped = true;
      unsubscribe();
      clearTimer();
      stopListening();
      asking.current = false;
    };
  }, [api]);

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
      // A box that is away (a reload while it restarts): the calm connection state, asked again
      // by itself when the box answers (patterns/feedback.md, Connection).
      <LoadFailure
        error={state.error}
        onRetry={() => {
          ask();
        }}
      >
        {/* A real answer of the box: a plain title, with what it said and its status muted
            under it, never the bare "The server answered 404" (patterns/feedback.md, Error). */}
        <div className={styles.gate}>
          <ErrorBlock title={t('startup.failed')} detail={startupDetail(t, state.error)}>
            <Button
              onClick={() => {
                ask();
              }}
            >
              {t('loadFailure.tryAgain')}
            </Button>
          </ErrorBlock>
        </div>
      </LoadFailure>
    );
  }
  if (state.session.state !== 'signedIn') {
    const firstRun = state.session.state === 'setup';
    return (
      <SignIn
        key={firstRun ? 'setup' : 'sign-in'}
        firstRun={firstRun}
        version={state.session.version}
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
