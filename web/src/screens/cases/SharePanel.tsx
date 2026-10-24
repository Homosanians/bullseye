import { useRef, useState } from 'react';
import { useApi } from '../../api/context';
import {
  SHARE_DURATIONS,
  type ShareCreated,
  type ShareDuration,
  type ShareLinkModel,
} from '../../api/types';
import { StatusText } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { Select } from '../../components/Select';
import { Status } from '../../components/Status';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import { reachSentence } from './caseText';
import styles from './cases.module.css';

const DURATION_LABEL: Readonly<Record<ShareDuration, string>> = {
  '1h': '1 hour',
  '1d': '1 day',
  '7d': '7 days',
  '30d': '30 days',
};

const VIEWER_OPTIONS = [1, 2, 3, 4, 5, 6].map((count) => ({
  value: count.toString(),
  label: count.toString(),
}));

const STATE_WORD: Readonly<
  Record<ShareLinkModel['state'], { label: string; tone: 'success' | 'muted' | 'danger' }>
> = {
  active: { label: 'Active', tone: 'success' },
  expired: { label: 'Expired', tone: 'muted' },
  revoked: { label: 'Revoked', tone: 'danger' },
};

const expiry = new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'short' });

export interface SharePanelProps {
  caseId: string;
  shares: readonly ShareLinkModel[];
  /** The user has Export on every camera of the case. */
  canShare: boolean;
  /** A link was made or revoked: the page's list follows. */
  onShares: (change: (was: ShareLinkModel[]) => ShareLinkModel[]) => void;
}

/**
 * The case's share links: make one, copy it once, see the others and revoke them. The new link is
 * held in this panel's state only; it is dropped when another is made, on "Done" and when the
 * panel goes. The box never shows it again. Where the user may not share there is no form, only
 * the reason.
 */
export function SharePanel({ caseId, shares, canShare, onShares }: SharePanelProps) {
  const api = useApi();
  const [expiresIn, setExpiresIn] = useState<ShareDuration>('1d');
  const [maxViewers, setMaxViewers] = useState(1);
  const [made, setMade] = useState<ShareCreated | null>(null);
  const [said, setSaid] = useState<string | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const field = useRef<HTMLInputElement>(null);

  async function create() {
    setBusy(true);
    setFailure(null);
    setSaid(null);
    setMade(null);
    try {
      const created = await api.createShare(caseId, expiresIn, maxViewers);
      setMade(created);
      onShares((was) => [...was, created.share]);
    } catch (error) {
      setFailure(describeError(error).title);
    } finally {
      setBusy(false);
    }
  }

  async function revoke(share: ShareLinkModel) {
    setFailure(null);
    try {
      await api.revokeShare(caseId, share.id);
      onShares((was) =>
        was.map((each) => (each.id === share.id ? { ...each, state: 'revoked' } : each)),
      );
      if (made?.share.id === share.id) setMade(null);
      setSaid('The link is revoked.');
    } catch (error) {
      setFailure(describeError(error).title);
    }
  }

  async function copy() {
    if (!made) return;
    try {
      await navigator.clipboard.writeText(made.link);
      setSaid('Copied.');
      return;
    } catch {
      // Over plain HTTP the page has no clipboard: select the link and ask the browser to copy it.
    }
    field.current?.focus();
    field.current?.select();
    let copied = false;
    try {
      // eslint-disable-next-line @typescript-eslint/no-deprecated
      copied = document.execCommand('copy');
    } catch {
      copied = false;
    }
    setSaid(copied ? 'Copied.' : 'The link is selected. Copy it with your keyboard or hold it.');
  }

  return (
    <div className={styles.sharePanel}>
      {canShare ? (
        <form
          className={styles.shareForm}
          aria-label="New share link"
          onSubmit={(event) => {
            event.preventDefault();
            void create();
          }}
        >
          <Select
            label="Link works for"
            options={SHARE_DURATIONS.map((value) => ({ value, label: DURATION_LABEL[value] }))}
            value={expiresIn}
            onChange={(event) => {
              setExpiresIn(event.target.value as ShareDuration);
            }}
          />
          <Select
            label="Devices that may open it"
            options={VIEWER_OPTIONS}
            value={maxViewers.toString()}
            onChange={(event) => {
              setMaxViewers(Number(event.target.value));
            }}
          />
          <Button variant="primary" type="submit" disabled={busy}>
            Create link
          </Button>
        </form>
      ) : (
        <p className={styles.hint}>
          You may share only cases whose every camera you may download from.
        </p>
      )}

      {made && (
        <div className={styles.madeLink}>
          <TextInput
            ref={field}
            label="Share link"
            value={made.link}
            readOnly
            onFocus={(event) => {
              event.target.select();
            }}
          />
          <div className={styles.madeActions}>
            <Button variant="primary" onClick={() => void copy()}>
              Copy
            </Button>
            <Button
              onClick={() => {
                setMade(null);
                setSaid(null);
              }}
            >
              Done
            </Button>
          </div>
          <p className={styles.hint}>{reachSentence(made.share.maxViewers)}</p>
          <p className={styles.hint}>This link is shown only now. A new link makes a new one.</p>
        </div>
      )}

      <Status className={styles.say}>{said}</Status>
      <ErrorAlert className={styles.alert}>{failure}</ErrorAlert>

      {shares.length > 0 && (
        <ul className={styles.shareList} aria-label="Share links">
          {shares.map((share) => {
            const word = STATE_WORD[share.state];
            return (
              <li key={share.id} className={styles.shareRow}>
                <span className={styles.shareFacts}>
                  <StatusText tone={word.tone}>{word.label}</StatusText>
                  <span>
                    {share.state === 'expired' ? 'Expired' : 'Expires'}{' '}
                    {expiry.format(new Date(share.expiresAt))}
                  </span>
                  <span>
                    {share.viewers.toString()} of {share.maxViewers.toString()} devices
                  </span>
                </span>
                {share.state === 'active' && (
                  <Button
                    variant="linkDanger"
                    className={styles.touchLink}
                    aria-label={`Revoke the link that expires ${expiry.format(new Date(share.expiresAt))}`}
                    onClick={() => void revoke(share)}
                  >
                    Revoke
                  </Button>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
