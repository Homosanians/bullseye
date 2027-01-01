import { useEffect, useLayoutEffect, useRef, useState, type SubmitEvent } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import {
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_TOO_MANY_ATTEMPTS,
  PROBLEM_VALIDATION,
} from '../api/types';
import { Button } from '../components/Button';
import { Modal } from '../components/Modal';
import { SavingFields } from '../components/SavingFields';
import { TextInput } from '../components/TextInput';
import { describeError } from './errors';
import { ErrorAlert } from './ErrorAlert';
import styles from './screens.module.css';
import { UnprotectedNote } from './UnprotectedNote';

export interface ChangePasswordProps {
  /**
   * The user must change the password before anything else: there is no Cancel, and the form says
   * why. Otherwise it is the user's own choice, from the account menu.
   */
  forced?: boolean;
  /** The password was changed. */
  onDone: () => void;
  /** Cancel; not offered (and not used) when `forced`. */
  onCancel?: () => void;
  /** The answer, where it came after the form was closed: Cancel does not stop what was sent. */
  onLateAnswer?: (answer: LatePasswordAnswer) => void;
}

/** What became of a password change whose form was closed before the answer. */
export type LatePasswordAnswer =
  { kind: 'changed' } | { kind: 'notChanged'; reason: string | null } | { kind: 'unknown' };

interface Failures {
  current?: string;
  next?: string;
  again?: string;
  /** Not about one field: shown in an alert. */
  general?: string;
}

/** "Too many tries; wait 30 seconds." */
function tooManyTries(seconds: number | undefined): string {
  if (seconds === undefined || seconds <= 0) return 'Too many tries; wait a little.';
  const rounded = Math.ceil(seconds);
  return `Too many tries; wait ${rounded} ${rounded === 1 ? 'second' : 'seconds'}.`;
}

/** Puts the server's refusal under the field it is about. Nothing in it comes from what was typed. */
function failuresOf(error: unknown): Failures {
  if (error instanceof ApiError) {
    switch (error.problem.type) {
      case PROBLEM_SIGN_IN_REFUSED:
        return { current: 'The current password is wrong.' };
      case PROBLEM_TOO_MANY_ATTEMPTS:
        return { general: tooManyTries(error.retryAfterSeconds) };
      case PROBLEM_VALIDATION: {
        const failures: Failures = {};
        for (const item of error.problem.errors ?? []) {
          if (item.path === 'currentPassword') failures.current ??= item.message;
          else if (item.path === 'newPassword') failures.next ??= item.message;
          else failures.general ??= item.message;
        }
        return failures.current || failures.next || failures.general
          ? failures
          : { general: error.problem.title };
      }
    }
    if (error.status === 429) return { general: tooManyTries(error.retryAfterSeconds) };
  }
  const message = describeError(error);
  return { general: [message.title, message.detail].filter(Boolean).join('. ') };
}

/** A refusal is the server's own word; without one (no answer, or a broken one) the change may have been made. */
function lateAnswerOf(error: unknown): LatePasswordAnswer {
  if (!(error instanceof ApiError) || error.status >= 500) return { kind: 'unknown' };
  const { current, next, general } = failuresOf(error);
  return { kind: 'notChanged', reason: current ?? next ?? general ?? null };
}

/**
 * The form that changes the signed-in user's password: the current one, the new one and the new
 * one again. The fields are uncontrolled, as the sign-in form's: a typed password lives only in
 * its field, is read once when the form is sent, and is emptied at that moment.
 */
export function ChangePassword({
  forced = false,
  onDone,
  onCancel,
  onLateAnswer,
}: ChangePasswordProps) {
  const api = useApi();
  const current = useRef<HTMLInputElement>(null);
  const next = useRef<HTMLInputElement>(null);
  const again = useRef<HTMLInputElement>(null);
  const [pending, setPending] = useState(false);
  const [failures, setFailures] = useState<Failures>({});
  // After a 429 the button stays off for the wait the server named.
  const [locked, setLocked] = useState(false);
  const unlock = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  // A layout effect: the focus is in the first field in the commit that shows the form.
  useLayoutEffect(() => {
    current.current?.focus();
    return () => {
      clearTimeout(unlock.current);
    };
  }, []);

  const closed = useRef(false);
  useEffect(() => {
    closed.current = false;
    return () => {
      closed.current = true;
    };
  }, []);

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending || locked) return;
    const old = current.current?.value ?? '';
    const typed = next.current?.value ?? '';
    const repeated = again.current?.value ?? '';
    const found: Failures = {};
    if (old === '') found.current = 'Enter your current password.';
    if (typed === '') found.next = 'Enter a new password.';
    else if (repeated !== typed) found.again = 'The two passwords differ.';
    if (found.current || found.next || found.again) {
      setFailures(found);
      return;
    }
    if (current.current) current.current.value = '';
    if (next.current) next.current.value = '';
    if (again.current) again.current.value = '';
    setPending(true);
    setFailures({});
    const done = () => {
      if (closed.current) onLateAnswer?.({ kind: 'changed' });
      else onDone();
    };
    api.changePassword(old, typed).then(done, (error: unknown) => {
      if (closed.current) {
        onLateAnswer?.(lateAnswerOf(error));
        return;
      }
      setPending(false);
      const refused = failuresOf(error);
      setFailures(refused);
      if (error instanceof ApiError && error.status === 429) {
        const wait = error.retryAfterSeconds;
        if (wait !== undefined && wait > 0) {
          setLocked(true);
          clearTimeout(unlock.current);
          unlock.current = setTimeout(() => {
            setLocked(false);
          }, wait * 1000);
        }
      }
    });
  }

  return (
    <form
      aria-label="Change password"
      className={styles.changePassword}
      onSubmit={submit}
      noValidate
    >
      <UnprotectedNote />
      <SavingFields className={styles.signInFields} busy={pending}>
        <TextInput
          ref={current}
          label="Current password"
          name="current-password"
          type="password"
          autoComplete="current-password"
          error={failures.current}
        />
        <TextInput
          ref={next}
          label="New password"
          name="new-password"
          type="password"
          autoComplete="new-password"
          error={failures.next}
        />
        <TextInput
          ref={again}
          label="New password again"
          name="new-password-again"
          type="password"
          autoComplete="new-password"
          error={failures.again}
        />
      </SavingFields>
      <ErrorAlert className={styles.signInAlert}>{failures.general ?? null}</ErrorAlert>
      <div className={styles.changePasswordActions}>
        {!forced && (
          <Button variant="text" onClick={onCancel}>
            Cancel
          </Button>
        )}
        <Button variant="primary" type="submit" busy={pending} disabled={locked}>
          Change password
        </Button>
      </div>
    </form>
  );
}

/** The form in a dialog, for the account menu and the phone's More sheet. */
export function ChangePasswordDialog({
  onDone,
  onClose,
  onLateAnswer,
}: {
  onDone: () => void;
  onClose: () => void;
  onLateAnswer: (answer: LatePasswordAnswer) => void;
}) {
  return (
    <Modal title="Change password" onClose={onClose}>
      <ChangePassword onDone={onDone} onCancel={onClose} onLateAnswer={onLateAnswer} />
    </Modal>
  );
}
