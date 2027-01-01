import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import { MAIL_SECURITIES, type MailServer } from '../../api/types';
import { ApiError } from '../../api/client';
import { Button, useConfirmation } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { NumberField } from '../../components/NumberField';
import { useSaveFailures } from '../../components/saveFailure';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingGroup, SettingRow, segmentedKind } from '../../components/SettingRow';
import { Status } from '../../components/Status';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import styles from './notifications.module.css';

type Security = (typeof MAIL_SECURITIES)[number];

/** The port each way of securing the connection usually has. */
export const MAIL_PORTS: Readonly<Record<Security, number>> = { starttls: 587, tls: 465 };

const SECURITY_CHOICES = [
  { value: 'starttls', label: 'STARTTLS' },
  { value: 'tls', label: 'TLS' },
] as const;

/** The one confirmed action here whose refusal is kept, on its question's button. */
const REMOVE = 'remove';

const EMPTY: MailServer = {
  configured: false,
  host: '',
  port: MAIL_PORTS.starttls,
  security: 'starttls',
  userName: '',
  passwordSet: false,
  fromAddress: '',
};

/**
 * The mail server the box sends e-mail through (admins). The password is never shown: the box says
 * only that one is stored, and "Change" opens a field for a new one.
 */
export function MailServerCard() {
  const api = useApi();
  const [saved, setSaved] = useState<MailServer | null>(null);
  const [draft, setDraft] = useState<MailServer>(EMPTY);
  const [portText, setPortText] = useState(String(EMPTY.port));
  const [changingPassword, setChangingPassword] = useState(false);
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  /** Save's own run: its button is busy (README rule 23); the others only wait. */
  const [savingNow, setSavingNow] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [refused, setRefused] = useState<Record<string, string>>({});
  // What a test sent stays in sight; a save or a removal is only said: the button and the card show it.
  const [result, setResult] = useState<string | null>(null);
  const [said, setSaid] = useState<string | null>(null);
  const saving = useConfirmation();
  const [removing, setRemoving] = useState(false);
  const removal = useSaveFailures();

  function take(server: MailServer) {
    setSaved(server);
    setDraft(server);
    setPortText(String(server.port));
    setChangingPassword(false);
    setPassword('');
  }

  useEffect(() => {
    let current = true;
    api.getMailServer().then(
      (server) => {
        if (current) take(server);
      },
      (failure: unknown) => {
        if (current) setError(describeError(failure).title);
      },
    );
    return () => {
      current = false;
    };
  }, [api]);

  const port = /^\d+$/.test(portText) ? Number(portText) : null;
  const showPasswordField = !draft.passwordSet || changingPassword;
  const dirty =
    saved !== null &&
    (draft.host !== saved.host ||
      port !== saved.port ||
      draft.security !== saved.security ||
      draft.userName !== saved.userName ||
      draft.fromAddress !== saved.fromAddress ||
      (showPasswordField && password !== ''));

  function chooseSecurity(security: Security) {
    // The usual port follows the choice; a port someone typed themselves stays.
    const usual = Object.values(MAIL_PORTS);
    if (port === null || usual.includes(port)) setPortText(String(MAIL_PORTS[security]));
    setDraft((now) => ({ ...now, security }));
  }

  async function run(action: () => Promise<void>, what: 'save' | 'other' = 'other') {
    setBusy(true);
    setSavingNow(what === 'save');
    setError(null);
    setRefused({});
    setResult(null);
    setSaid(null);
    try {
      await action();
    } catch (failure) {
      if (failure instanceof ApiError && failure.problem.errors) {
        const fields: Record<string, string> = {};
        for (const entry of failure.problem.errors) fields[entry.path] = entry.message;
        setRefused(fields);
      }
      const { title, detail } = describeError(failure);
      setError(detail ? `${title}. ${detail}` : title);
    } finally {
      setBusy(false);
      setSavingNow(false);
    }
  }

  const save = () =>
    run(async () => {
      if (port === null) {
        setRefused({ port: 'The port must be a number.' });
        return;
      }
      const server = await api.putMailServer({
        host: draft.host.trim(),
        port,
        security: draft.security,
        userName: draft.userName,
        fromAddress: draft.fromAddress.trim(),
        // Left out, the stored password stays.
        ...(showPasswordField && password !== '' ? { password } : {}),
      });
      take(server);
      setSaid('Mail server saved.');
      saving.confirm('Saved');
    }, 'save');

  const sendTest = () =>
    run(async () => {
      const answer = await api.testNotification('email');
      setResult(
        answer.problem ??
          (answer.sent > 0 ? 'A test e-mail was sent to your address.' : 'No e-mail was sent.'),
      );
    });

  const remove = () =>
    run(async () => {
      removal.succeed(REMOVE);
      try {
        await api.deleteMailServer();
      } catch (refused) {
        removal.fail(REMOVE, 'Remove', describeError(refused).title);
        // Cancelled while it ran: the question comes back with the reason.
        setRemoving(true);
        return;
      }
      setRemoving(false);
      take(EMPTY);
      setSaid('The mail server was removed.');
    });

  return (
    <SettingGroup
      title="Mail server"
      info="Bullseye sends e-mail notices and invites through this mail server."
      footer={
        <>
          <Button
            variant="primary"
            disabled={!savingNow && (busy || !dirty)}
            busy={savingNow}
            confirmed={dirty ? null : saving.confirmed}
            onClick={() => {
              void save();
            }}
          >
            Save
          </Button>
          <Button
            variant="link"
            className={styles.action}
            disabled={busy || dirty || !saved?.configured}
            onClick={() => {
              void sendTest();
            }}
          >
            Send a test e-mail
          </Button>
          {saved?.configured === true && (
            <Button
              variant="linkDanger"
              className={styles.action}
              disabled={busy}
              onClick={() => {
                setRemoving(true);
              }}
            >
              Remove
            </Button>
          )}
        </>
      }
    >
      {/* The fields are drawn while the box answers, shut, so the card does not jump. */}
      <fieldset className={styles.plainSet} disabled={saved === null}>
        <SettingRow
          label="Mail host"
          error={refused.host}
          info="The address of your mail provider's outgoing (SMTP) server."
        >
          {(ids) => (
            <TextInput
              id={ids.controlId}
              label="Mail host"
              hideLabel
              value={draft.host}
              invalid={ids.invalid}
              autoComplete="off"
              onChange={(event) => {
                setDraft({ ...draft, host: event.target.value });
              }}
            />
          )}
        </SettingRow>
        <SettingRow
          {...segmentedKind(SECURITY_CHOICES, draft.security)}
          label="Security"
          labelFor="group"
          error={refused.security}
        >
          {(ids) => (
            <SegmentedControl
              label="Security"
              options={SECURITY_CHOICES}
              value={draft.security}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={chooseSecurity}
            />
          )}
        </SettingRow>
        <SettingRow
          label="Mail port"
          error={refused.port}
          note="587 is usual for STARTTLS and 465 for TLS."
        >
          {(ids) => (
            <NumberField
              id={ids.controlId}
              label="Mail port"
              externalLabel
              value={portText}
              min={1}
              max={65535}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={setPortText}
            />
          )}
        </SettingRow>
        <SettingRow label="User name" error={refused.userName}>
          {(ids) => (
            <TextInput
              id={ids.controlId}
              label="User name"
              hideLabel
              value={draft.userName}
              invalid={ids.invalid}
              autoComplete="off"
              onChange={(event) => {
                setDraft({ ...draft, userName: event.target.value });
              }}
            />
          )}
        </SettingRow>
        <SettingRow
          label="Password"
          labelFor={showPasswordField ? 'field' : 'group'}
          error={refused.password}
          info="Gmail and Yandex need an app password, made in the account's security settings."
        >
          {(ids) =>
            showPasswordField ? (
              <span className={styles.passwordSet}>
                <TextInput
                  id={ids.controlId}
                  label="Password"
                  hideLabel
                  type="password"
                  value={password}
                  invalid={ids.invalid}
                  autoComplete="new-password"
                  placeholder={draft.passwordSet ? 'New password' : undefined}
                  onChange={(event) => {
                    setPassword(event.target.value);
                  }}
                />
                {draft.passwordSet && (
                  <Button
                    variant="link"
                    className={styles.action}
                    onClick={() => {
                      setChangingPassword(false);
                      setPassword('');
                    }}
                  >
                    Keep current
                  </Button>
                )}
              </span>
            ) : (
              <span className={styles.passwordSet}>
                <span>Password is set</span>
                <Button
                  variant="link"
                  className={styles.action}
                  onClick={() => {
                    setChangingPassword(true);
                  }}
                >
                  Change
                </Button>
              </span>
            )
          }
        </SettingRow>
        <SettingRow label="Mail from address" error={refused.fromAddress}>
          {(ids) => (
            <TextInput
              id={ids.controlId}
              label="Mail from address"
              hideLabel
              type="email"
              value={draft.fromAddress}
              invalid={ids.invalid}
              autoComplete="off"
              onChange={(event) => {
                setDraft({ ...draft, fromAddress: event.target.value });
              }}
            />
          )}
        </SettingRow>
      </fieldset>
      <Status className={styles.result}>{result}</Status>
      <Status className="sr-only">{said}</Status>
      <ErrorAlert>{error}</ErrorAlert>
      {removing && (
        <ConfirmDialog
          title="Remove the mail server?"
          confirmLabel="Remove"
          destructive
          busy={busy}
          saveFailure={removal.of(REMOVE)}
          onCancel={() => {
            setRemoving(false);
          }}
          onConfirm={() => {
            void remove();
          }}
        >
          The server stops sending e-mail, and e-mail notices and invites go no further until a mail
          server is set again.
          {removal.announcer}
        </ConfirmDialog>
      )}
    </SettingGroup>
  );
}
