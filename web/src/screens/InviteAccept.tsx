import { UserPlus } from 'lucide-react';
import { useEffect, useRef, useState, type SubmitEvent } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import { PROBLEM_INVITE_NOT_VALID, PROBLEM_VALIDATION } from '../api/types';
import { Button } from '../components/Button';
import { Card } from '../components/Card';
import { SavingFields } from '../components/SavingFields';
import { TextInput } from '../components/TextInput';
import { navigate, replaceAddress } from '../navigation';
import { describeError } from './errors';
import { ErrorAlert } from './ErrorAlert';
import styles from './screens.module.css';
import { UnprotectedNote } from './UnprotectedNote';

const NOT_VALID = 'This invite has expired or was already used. Ask your admin for a new one.';

/** Where this tab keeps the token once the address has dropped it: a reload or a second load finds it. */
const KEPT = 'bullseye.invite';

/** The token of `#/invite/<token>`; empty when the address has none. */
function tokenOf(hash: string): string {
  const parts = hash.replace(/^#\/?/, '').split('?')[0]?.split('/') ?? [];
  return parts[0] === 'invite' ? decodeURIComponent(parts[1] ?? '') : '';
}

/**
 * The token from the address, kept for this tab; without one in the address, the one this tab kept. The address
 * loses the token (it stays out of the history), so without this a reload said the invite had expired.
 */
function readToken(hash: string): string {
  const fromAddress = tokenOf(hash);
  try {
    if (fromAddress !== '') {
      sessionStorage.setItem(KEPT, fromAddress);
      return fromAddress;
    }
    return sessionStorage.getItem(KEPT) ?? '';
  } catch {
    return fromAddress;
  }
}

function forgetToken() {
  try {
    sessionStorage.removeItem(KEPT);
  } catch {
    // Nothing was kept.
  }
}

type Inspected = { state: 'loading' } | { state: 'invalid' } | { state: 'valid'; name: string };

/**
 * The page behind an invite link (`#/invite/<token>`), for someone with no account session yet:
 * it names the person the invite is for and asks for a password. The token is read once, kept
 * in this page's memory and taken out of the address bar (the fragment is never sent to a server,
 * but it would stay in the history and in a shared screen); it goes to the box only in the body of
 * the two calls.
 */
export function InviteAccept() {
  const api = useApi();
  const [token] = useState(() => readToken(window.location.hash));
  const [inspected, setInspected] = useState<Inspected>(
    token === '' ? { state: 'invalid' } : { state: 'loading' },
  );
  const password = useRef<HTMLInputElement>(null);
  const again = useRef<HTMLInputElement>(null);
  const [pending, setPending] = useState(false);
  const [failures, setFailures] = useState<{ password?: string; again?: string; general?: string }>(
    {},
  );

  useEffect(() => {
    // The token has been read: the address keeps only the page.
    replaceAddress('#/invite');
    if (token === '') return;
    let alive = true;
    api.inspectInvite(token).then(
      (found) => {
        if (alive) setInspected({ state: 'valid', name: found.userName });
      },
      (error: unknown) => {
        if (!alive) return;
        if (error instanceof ApiError && error.problem.type === PROBLEM_INVITE_NOT_VALID) {
          setInspected({ state: 'invalid' });
        } else {
          setInspected({ state: 'invalid' });
          setFailures({ general: describeError(error).title });
        }
      },
    );
    return () => {
      alive = false;
    };
  }, [api, token]);

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending) return;
    const typed = password.current?.value ?? '';
    const repeated = again.current?.value ?? '';
    if (typed === '') {
      setFailures({ password: 'Enter a password.' });
      return;
    }
    if (repeated !== typed) {
      setFailures({ again: 'The two passwords differ.' });
      return;
    }
    if (password.current) password.current.value = '';
    if (again.current) again.current.value = '';
    setPending(true);
    setFailures({});
    api.acceptInvite(token, typed).then(
      () => {
        forgetToken();
        navigate('#/live');
      },
      (error: unknown) => {
        setPending(false);
        if (error instanceof ApiError && error.problem.type === PROBLEM_INVITE_NOT_VALID) {
          forgetToken();
          setInspected({ state: 'invalid' });
        } else if (error instanceof ApiError && error.problem.type === PROBLEM_VALIDATION) {
          const first = error.problem.errors?.[0]?.message;
          setFailures({ password: first ?? error.problem.title });
        } else {
          setFailures({ general: describeError(error).title });
        }
      },
    );
  }

  return (
    <div className={styles.publicPage}>
      <main className={styles.publicCard}>
        <h1 className="sr-only">Invitation</h1>
        <Card title="Invitation" icon={UserPlus}>
          {inspected.state === 'invalid' && (
            <>
              <p>{NOT_VALID}</p>
              <ErrorAlert className={styles.signInAlert}>{failures.general ?? null}</ErrorAlert>
            </>
          )}
          {inspected.state === 'valid' && (
            <form aria-label="Choose a password" onSubmit={submit} noValidate>
              <p>Welcome, {inspected.name}. Choose a password for Bullseye.</p>
              <UnprotectedNote />
              <SavingFields className={styles.signInFields} busy={pending}>
                <TextInput
                  ref={password}
                  label="Password"
                  name="new-password"
                  type="password"
                  autoComplete="new-password"
                  error={failures.password}
                />
                <TextInput
                  ref={again}
                  label="Password again"
                  name="new-password-again"
                  type="password"
                  autoComplete="new-password"
                  error={failures.again}
                />
              </SavingFields>
              <ErrorAlert className={styles.signInAlert}>{failures.general ?? null}</ErrorAlert>
              <div className={styles.changePasswordActions}>
                <Button variant="primary" type="submit" disabled={pending}>
                  Set password
                </Button>
              </div>
            </form>
          )}
        </Card>
      </main>
    </div>
  );
}
