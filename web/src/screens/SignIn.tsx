import { useEffect, useId, useLayoutEffect, useRef, useState, type SubmitEvent } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import {
  PROBLEM_SETUP_DONE,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_TOO_MANY_ATTEMPTS,
  PROBLEM_VALIDATION,
  type Session,
} from '../api/types';
import { Button } from '../components/Button';
import { Status } from '../components/Status';
import { TextInput } from '../components/TextInput';
import { describeError } from './errors';
import { ErrorAlert } from './ErrorAlert';
import styles from './screens.module.css';

export interface SignInProps {
  /** A box without an account: the form makes the first one, an admin. */
  firstRun: boolean;
  /** Something to tell the user before they type, such as that the session ended. */
  notice: string | null;
  onSignedIn: (session: Session) => void;
  /** The server says the first account exists already: ask who is signed in again. */
  onSetupDone: () => void;
}

function waitWords(seconds: number | undefined): string {
  if (seconds === undefined || seconds <= 0) return 'Try again later.';
  if (seconds < 120)
    return `Try again in about ${seconds} ${seconds === 1 ? 'second' : 'seconds'}.`;
  return `Try again in about ${Math.ceil(seconds / 60)} minutes.`;
}

/** What to tell the user about a refused sign-in or setup. Nothing in it comes from the input. */
function describeFailure(error: unknown): string {
  if (error instanceof ApiError) {
    switch (error.problem.type) {
      case PROBLEM_SIGN_IN_REFUSED:
        return 'The user name or password is wrong.';
      case PROBLEM_TOO_MANY_ATTEMPTS:
        return `Too many attempts. ${waitWords(error.retryAfterSeconds)}`;
      case PROBLEM_VALIDATION:
        return [
          error.problem.title,
          ...(error.problem.errors ?? []).map((item) => item.message),
        ].join(' ');
    }
  }
  const message = describeError(error);
  return [message.title, message.detail].filter(Boolean).join('. ');
}

/**
 * The sign-in form, and on a new box the form that makes the first account.
 *
 * The password fields are uncontrolled: the typed password lives only in the field, is read once
 * when the form is sent, and the field is emptied at that moment. It is in no component state.
 */
export function SignIn({ firstRun, notice, onSignedIn, onSetupDone }: SignInProps) {
  const api = useApi();
  const titleId = useId();
  const mismatchId = useId();
  const username = useRef<HTMLInputElement>(null);
  const password = useRef<HTMLInputElement>(null);
  const repeat = useRef<HTMLInputElement>(null);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [mismatch, setMismatch] = useState(false);
  const [filled, setFilled] = useState(false);
  const [touched, setTouched] = useState(false);
  // After a 429 the button stays off for the wait the server named.
  const [locked, setLocked] = useState(false);
  const unlock = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  // A layout effect, not a passive one: the focus is in the first field in the same commit that
  // puts the form in the page. A passive effect runs later, after the form may be painted, and on a
  // slow device the first keys typed, or filled in by a password manager, would go to the page.
  useLayoutEffect(() => {
    username.current?.focus();
  }, []);

  useEffect(() => {
    return () => {
      clearTimeout(unlock.current);
    };
  }, []);

  function check() {
    setTouched(true);
    const typed = password.current?.value ?? '';
    const again = repeat.current?.value ?? '';
    setMismatch(firstRun && again !== '' && again !== typed);
    setFilled(
      (username.current?.value.trim() ?? '') !== '' &&
        typed !== '' &&
        (!firstRun || again === typed),
    );
  }

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const name = username.current?.value.trim() ?? '';
    const typed = password.current?.value ?? '';
    if (pending || locked || name === '' || typed === '' || (firstRun && !filled)) return;
    if (password.current) password.current.value = '';
    if (repeat.current) repeat.current.value = '';
    setFilled(false);
    setMismatch(false);
    setPending(true);
    setFailure(null);
    const request = { username: name, password: typed };
    (firstRun ? api.setUp(request) : api.signIn(request)).then(onSignedIn, (error: unknown) => {
      if (firstRun && error instanceof ApiError && error.problem.type === PROBLEM_SETUP_DONE) {
        onSetupDone();
        return;
      }
      setPending(false);
      setFailure(describeFailure(error));
      if (
        error instanceof ApiError &&
        error.problem.type === PROBLEM_TOO_MANY_ATTEMPTS &&
        error.retryAfterSeconds !== undefined &&
        error.retryAfterSeconds > 0
      ) {
        setLocked(true);
        clearTimeout(unlock.current);
        unlock.current = setTimeout(() => {
          setLocked(false);
        }, error.retryAfterSeconds * 1000);
      }
    });
  }

  const hint =
    firstRun && touched && !pending
      ? mismatch
        ? 'Create account is unavailable. The two passwords differ.'
        : filled
          ? null
          : 'Create account is unavailable. Fill in the user name and both password fields.'
      : null;

  return (
    <div className={styles.gate}>
      <form className={styles.signIn} aria-labelledby={titleId} onSubmit={submit} onInput={check}>
        <h1 id={titleId} className={styles.signInTitle}>
          {firstRun ? 'Create the admin account' : 'Sign in'}
        </h1>
        {firstRun && (
          <p className={styles.signInHelp}>
            This server has no account yet. The one you make now can do everything on it.
          </p>
        )}
        <Status className={styles.signInNotice}>{notice}</Status>
        <fieldset className={styles.signInFields} disabled={pending}>
          <TextInput
            ref={username}
            label="Username"
            name="username"
            autoComplete="username"
            autoCapitalize="none"
            spellCheck={false}
            required
          />
          <TextInput
            ref={password}
            label="Password"
            name="password"
            type="password"
            autoComplete={firstRun ? 'new-password' : 'current-password'}
            required
          />
          {firstRun && (
            <TextInput
              ref={repeat}
              label="Repeat the password"
              name="repeat"
              type="password"
              autoComplete="new-password"
              invalid={mismatch}
              aria-describedby={mismatch ? mismatchId : undefined}
              required
            />
          )}
          {mismatch && (
            <p id={mismatchId} className={styles.signInMismatch}>
              The two passwords differ.
            </p>
          )}
          <Button
            variant="primary"
            type="submit"
            disabled={pending || locked || (firstRun && (!filled || mismatch))}
          >
            {firstRun ? 'Create account' : 'Sign in'}
          </Button>
        </fieldset>
        {firstRun && (
          <div data-testid="create-hint">
            <Status className="sr-only">{hint}</Status>
          </div>
        )}
        <ErrorAlert className={styles.signInAlert}>{failure}</ErrorAlert>
      </form>
    </div>
  );
}
