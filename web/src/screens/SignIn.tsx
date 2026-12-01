import type { TFunction } from 'i18next';
import { useEffect, useId, useLayoutEffect, useRef, useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import {
  PROBLEM_SETUP_CODE_REFUSED,
  PROBLEM_SETUP_DONE,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_TOO_MANY_ATTEMPTS,
  PROBLEM_VALIDATION,
  type Session,
} from '../api/types';
import { Button } from '../components/Button';
import { SourceCode } from '../components/SourceCode';
import { Status } from '../components/Status';
import { TextInput } from '../components/TextInput';
import { describeError } from './errors';
import { ErrorAlert } from './ErrorAlert';
import styles from './screens.module.css';

export interface SignInProps {
  /** A box without an account: the form makes the first one, an admin. */
  firstRun: boolean;
  /** The version the server runs: the page links to its source (AGPL section 13), signed in or not. */
  version: string;
  /** Something to tell the user before they type, such as that the session ended. */
  notice: string | null;
  onSignedIn: (session: Session) => void;
  /** The server says the first account exists already: ask who is signed in again. */
  onSetupDone: () => void;
}

/** Too many attempts, with the wait the server named: seconds under two minutes, else minutes. */
function tooManyAttempts(t: TFunction, seconds: number | undefined): string {
  if (seconds === undefined || seconds <= 0) return t('signIn.tooManyAttempts');
  if (seconds < 120) return t('signIn.tooManyAttemptsSeconds', { seconds });
  return t('signIn.tooManyAttemptsMinutes', { minutes: Math.ceil(seconds / 60) });
}

/**
 * What to tell the user about a refused sign-in or setup. Nothing in it comes from the input. A
 * validation problem and an unreachable server are still told in the server's and the shared
 * error words: they move to catalog keys with the server's texts (phase 2).
 */
function describeFailure(t: TFunction, error: unknown): string {
  if (error instanceof ApiError) {
    switch (error.problem.type) {
      case PROBLEM_SIGN_IN_REFUSED:
        return t('signIn.refused');
      case PROBLEM_TOO_MANY_ATTEMPTS:
        return tooManyAttempts(t, error.retryAfterSeconds);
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
 * The sign-in form, and on a new box the form that makes the first account. That one first asks
 * for the setup code the box printed to its log at start, and says where to find it.
 *
 * The password fields are uncontrolled: the typed password lives only in the field, is read once
 * when the form is sent, and the field is emptied at that moment. It is in no component state.
 * The setup code is uncontrolled too, and stays in its field so a typo can be corrected.
 */
export function SignIn({ firstRun, version, notice, onSignedIn, onSetupDone }: SignInProps) {
  const api = useApi();
  const { t } = useTranslation('core');
  const titleId = useId();
  const mismatchId = useId();
  const codeHelpId = useId();
  const setupCode = useRef<HTMLInputElement>(null);
  const username = useRef<HTMLInputElement>(null);
  const password = useRef<HTMLInputElement>(null);
  const repeat = useRef<HTMLInputElement>(null);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [mismatch, setMismatch] = useState(false);
  const [filled, setFilled] = useState(false);
  const [touched, setTouched] = useState(false);
  // The server refused the setup code: said under its field until it is typed again.
  const [codeRefused, setCodeRefused] = useState(false);
  // After a 429 the button stays off for the wait the server named.
  const [locked, setLocked] = useState(false);
  const unlock = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  // A layout effect, not a passive one: the focus is in the first field in the same commit that
  // puts the form in the page. A passive effect runs later, after the form may be painted, and on a
  // slow device the first keys typed, or filled in by a password manager, would go to the page.
  useLayoutEffect(() => {
    (setupCode.current ?? username.current)?.focus();
  }, []);

  useEffect(() => {
    return () => {
      clearTimeout(unlock.current);
    };
  }, []);

  // A refused setup code: the focus goes to its field, in the commit that enables it again.
  useLayoutEffect(() => {
    if (codeRefused && !pending) setupCode.current?.focus();
  }, [codeRefused, pending]);

  function check() {
    setTouched(true);
    const typed = password.current?.value ?? '';
    const again = repeat.current?.value ?? '';
    setMismatch(firstRun && again !== '' && again !== typed);
    setFilled(
      (username.current?.value.trim() ?? '') !== '' &&
        typed !== '' &&
        (!firstRun || (again === typed && (setupCode.current?.value.trim() ?? '') !== '')),
    );
  }

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const name = username.current?.value.trim() ?? '';
    const typed = password.current?.value ?? '';
    const code = setupCode.current?.value.trim() ?? '';
    if (pending || locked || name === '' || typed === '' || (firstRun && !filled)) return;
    if (password.current) password.current.value = '';
    if (repeat.current) repeat.current.value = '';
    setFilled(false);
    setMismatch(false);
    setPending(true);
    setFailure(null);
    setCodeRefused(false);
    const request = { username: name, password: typed };
    (firstRun ? api.setUp({ ...request, setupCode: code }) : api.signIn(request)).then(
      onSignedIn,
      (error: unknown) => {
        if (firstRun && error instanceof ApiError && error.problem.type === PROBLEM_SETUP_DONE) {
          onSetupDone();
          return;
        }
        setPending(false);
        if (error instanceof ApiError && error.problem.type === PROBLEM_SETUP_CODE_REFUSED) {
          // Said under the code's field, which keeps what was typed; the focus goes back to it
          // once the fields are enabled again (below).
          setCodeRefused(true);
          return;
        }
        setFailure(describeFailure(t, error));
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
      },
    );
  }

  const hint =
    firstRun && touched && !pending
      ? mismatch
        ? t('signIn.createUnavailableDiffer')
        : filled
          ? null
          : t('signIn.createUnavailableEmpty')
      : null;

  return (
    <div className={styles.gate}>
      <form className={styles.signIn} aria-labelledby={titleId} onSubmit={submit} onInput={check}>
        <h1 id={titleId} className={styles.signInTitle}>
          {firstRun ? t('signIn.createTitle') : t('signIn.title')}
        </h1>
        {firstRun && <p className={styles.signInHelp}>{t('signIn.createHelp')}</p>}
        <Status className={styles.signInNotice}>{notice}</Status>
        <fieldset className={styles.signInFields} disabled={pending}>
          {firstRun && (
            <>
              <TextInput
                ref={setupCode}
                label={t('signIn.setupCode')}
                name="setupCode"
                autoComplete="one-time-code"
                autoCapitalize="characters"
                spellCheck={false}
                error={codeRefused ? t('signIn.setupCodeRefused') : undefined}
                onInput={() => {
                  setCodeRefused(false);
                }}
                {...(codeRefused ? {} : { 'aria-describedby': codeHelpId })}
                required
              />
              <p id={codeHelpId} className={styles.signInHelp}>
                {t('signIn.setupCodeHelp')}
              </p>
            </>
          )}
          <TextInput
            ref={username}
            label={t('signIn.username')}
            name="username"
            autoComplete="username"
            autoCapitalize="none"
            spellCheck={false}
            required
          />
          <TextInput
            ref={password}
            label={t('signIn.password')}
            name="password"
            type="password"
            autoComplete={firstRun ? 'new-password' : 'current-password'}
            required
          />
          {firstRun && (
            <TextInput
              ref={repeat}
              label={t('signIn.repeatPassword')}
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
              {t('signIn.passwordsDiffer')}
            </p>
          )}
          <Button
            variant="primary"
            type="submit"
            disabled={pending || locked || (firstRun && (!filled || mismatch))}
          >
            {firstRun ? t('signIn.createSubmit') : t('signIn.submit')}
          </Button>
        </fieldset>
        {firstRun && (
          <div data-testid="create-hint">
            <Status className="sr-only">{hint}</Status>
          </div>
        )}
        <ErrorAlert className={styles.signInAlert}>{failure}</ErrorAlert>
      </form>
      <footer className={styles.signInFooter}>
        <SourceCode version={version} />
      </footer>
    </div>
  );
}
