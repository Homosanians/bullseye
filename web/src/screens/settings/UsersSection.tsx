import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Plus } from 'lucide-react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { Invite, UserSummary } from '../../api/types';
import { StatusText, type StatusWordTone } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { Modal, ModalActions } from '../../components/Modal';
import { SettingNote } from '../../components/SettingRow';
import { Status } from '../../components/Status';
import { Table, type TableColumn } from '../../components/Table';
import { TextInput } from '../../components/TextInput';
import { formatDateTime } from '../../time/boxTime';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { describeError } from '../errors';
import { formatDay, formatLastEvent } from '../format';
import { useNow } from '../useNow';
import settingsStyles from './settings.module.css';
import { LEVEL_LABEL } from './PermissionTree';
import { scopeWords } from './ScopeField';
import styles from './users.module.css';
import { UserPanel } from './UserPanel';
import { useCameraNames } from './useCameraNames';

const STATUS_WORD: Readonly<
  Record<UserSummary['status'], { label: string; tone: StatusWordTone }>
> = {
  active: { label: 'Active', tone: 'success' },
  invited: { label: 'Invited', tone: 'info' },
  disabled: { label: 'Disabled', tone: 'muted' },
};

/** The first letters of the first two words of a name: "Ann Lee" is "AL". */
export function initials(name: string): string {
  const letters = name
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((word) => Array.from(word)[0] ?? '');
  return letters.join('').toUpperCase();
}

function Avatar({ name }: { name: string }) {
  return (
    <span className={styles.avatar} aria-hidden="true">
      {initials(name)}
    </span>
  );
}

const DAY_MS = 86_400_000;

/** Last activity as relative time: "3 hours ago", "4 days ago", a date after a month. */
export function lastActive(iso: string, now: number): string {
  const age = now - Date.parse(iso);
  if (age < DAY_MS) return formatLastEvent(iso, now);
  const days = Math.floor(age / DAY_MS);
  if (days <= 30) return `${days.toString()} ${days === 1 ? 'day' : 'days'} ago`;
  return formatDay(iso);
}

function expires(iso: string): string {
  return formatDateTime(iso);
}

interface ShownInvite {
  invite: Invite;
  userName: string;
  email: string | null;
}

/**
 * The invite link, once. It is held in this dialog's state only: closing the dialog drops it, and
 * the box does not show it again (a new invite makes a new link). It is never put in an address
 * the app asks for.
 */
function InviteDialog({ shown, onClose }: { shown: ShownInvite; onClose: () => void }) {
  const field = useRef<HTMLInputElement>(null);
  const [said, setSaid] = useState<string | null>(null);
  const { invite, userName, email } = shown;

  async function copy() {
    const input = field.current;
    try {
      await navigator.clipboard.writeText(invite.link);
      setSaid('Copied.');
      return;
    } catch {
      // A page opened over plain HTTP has no clipboard: select the link and ask the browser to copy it.
    }
    input?.focus();
    input?.select();
    let copied = false;
    try {
      // The only way to copy over plain HTTP, where the page has no clipboard.
      // eslint-disable-next-line @typescript-eslint/no-deprecated
      copied = document.execCommand('copy');
    } catch {
      copied = false;
    }
    setSaid(copied ? 'Copied.' : 'The link is selected. Copy it with your keyboard or hold it.');
  }

  return (
    <Modal title="Invite link" onClose={onClose}>
      <p>
        Pass this link on to {userName}. They open it to choose a password. It works once, until{' '}
        {expires(invite.expiresAt)}.
      </p>
      <TextInput
        ref={field}
        label="Invite link"
        value={invite.link}
        readOnly
        className={styles.linkBox}
        onFocus={(event) => {
          event.target.select();
        }}
      />
      <div className={styles.dialogActions}>
        <Button variant="primary" onClick={() => void copy()}>
          Copy
        </Button>
      </div>
      <Status>{said}</Status>
      {invite.emailed && email && <p>It was also sent to {email}.</p>}
      {!invite.emailed && invite.emailNotice && <p>{invite.emailNotice}</p>}
      <p className={styles.hint}>This link is shown only now. A new invite makes a new link.</p>
      <ModalActions>
        <Button block onClick={onClose}>
          Done
        </Button>
      </ModalActions>
    </Modal>
  );
}

type Open = { id: string } | 'new' | null;

/**
 * Settings › Users & Access: everyone who can sign in, as a dense table (cards on a phone). A row
 * opens the person's panel; "Add user" opens an empty one. For administrators only: anyone else
 * is shown nothing, and the server refuses the calls anyway.
 */
export function UsersSection({ onDirty }: { onDirty?: (dirty: boolean) => void } = {}) {
  const api = useApi();
  const { isAdmin } = usePermissions();
  const phone = useMediaQuery(PHONE_QUERY);
  const now = useNow(30_000);
  const cameras = useCameraNames(isAdmin);
  const [users, setUsers] = useState<UserSummary[] | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [open, setOpen] = useState<Open>(null);
  const [dirty, setDirty] = useState(false);
  // The page's leave guard is told whether the open panel holds unsaved changes; gone, it holds none.
  const report = useRef(onDirty);
  useEffect(() => {
    report.current = onDirty;
  });
  useEffect(() => {
    report.current?.(dirty);
  }, [dirty]);
  useEffect(
    () => () => {
      report.current?.(false);
    },
    [],
  );
  const [asking, setAsking] = useState<Open | undefined>(undefined);
  const [shown, setShown] = useState<ShownInvite | null>(null);

  const load = useCallback(() => {
    api.listUsers().then(
      (list) => {
        setUsers(list);
        setProblem(null);
      },
      (error: unknown) => {
        const message = describeError(error);
        setProblem([message.title, message.detail].filter(Boolean).join('. '));
      },
    );
  }, [api]);

  useEffect(() => {
    if (isAdmin) load();
  }, [isAdmin, load]);

  const columns = useMemo<readonly TableColumn<UserSummary>[]>(
    () => [
      {
        key: 'avatar',
        header: 'Initials',
        hideHeader: true,
        kind: 'type',
        width: 48,
        render: (user) => <Avatar name={user.name} />,
      },
      {
        key: 'name',
        width: 140,
        header: 'Name',
        render: (user) => (
          <span className={styles.nameCell}>
            {user.name}
            {user.isYou && <Badge variant="subtle">You</Badge>}
          </span>
        ),
      },
      {
        key: 'status',
        header: 'Status',
        width: 88,
        render: (user) => (
          <StatusText tone={STATUS_WORD[user.status].tone}>
            {STATUS_WORD[user.status].label}
          </StatusText>
        ),
      },
      { key: 'email', header: 'E-mail', render: (user) => user.email ?? 'None' },
      {
        key: 'last',
        header: 'Last active',
        width: 120,
        render: (user) =>
          user.lastActiveAt === null ? 'Never' : lastActive(user.lastActiveAt, now),
      },
      { key: 'level', header: 'Level', width: 88, render: (user) => LEVEL_LABEL[user.level] },
      {
        key: 'cameras',
        header: 'Cameras',
        width: 96,
        render: (user) => (user.level === 'full' ? 'All' : scopeWords(user.viewScope)),
      },
    ],
    [now],
  );

  /** Opens a panel; with unsaved changes in the one open, asks first. */
  function choose(target: Open) {
    const same =
      target === open ||
      (target !== null &&
        open !== null &&
        target !== 'new' &&
        open !== 'new' &&
        target.id === open.id);
    if (same) return;
    if (dirty) setAsking(target);
    else setOpen(target);
  }

  const person =
    open !== null && open !== 'new' ? (users?.find((u) => u.id === open.id) ?? null) : null;
  const panelOpen = open === 'new' || person !== null;

  if (!isAdmin) return null;

  return (
    <div className={panelOpen && !phone ? settingsStyles.dockedRoom : undefined}>
      <div className={styles.stackGap}>
        <div className={styles.listHead}>
          <h3 className={styles.listTitle}>Users</h3>
          {users !== null && <span className={styles.listCount}>{users.length}</span>}
          <InfoTip about="Users">
            Everyone who can sign in to this server. Full is an administrator; the other levels
            watch, and Custom chooses what each person may do.
          </InfoTip>
          {!phone && (
            <Button
              variant="primary"
              aria-haspopup="dialog"
              className={styles.listEnd}
              onClick={() => {
                choose('new');
              }}
            >
              <Icon icon={Plus} />
              Add user
            </Button>
          )}
        </div>
        {phone && (
          <Button
            block
            aria-haspopup="dialog"
            className={styles.tapLink}
            onClick={() => {
              choose('new');
            }}
          >
            Add user
          </Button>
        )}
        {problem !== null && (
          <p role="alert" className={styles.danger}>
            {problem}{' '}
            <Button variant="link" className={styles.tapLink} onClick={load}>
              Try again
            </Button>
          </p>
        )}
        {phone ? (
          users === null ? (
            <SettingNote>{problem ? 'No list.' : 'Loading users…'}</SettingNote>
          ) : (
            <ul className={styles.cards} aria-label="Users">
              {users.map((user) => (
                <li key={user.id}>
                  <button
                    type="button"
                    className={styles.card}
                    aria-pressed={person?.id === user.id}
                    onClick={() => {
                      choose({ id: user.id });
                    }}
                  >
                    <Avatar name={user.name} />
                    <span className={styles.cardText}>
                      <span>
                        {user.name} {user.isYou && <Badge variant="subtle">You</Badge>}
                      </span>
                      <span className={styles.cardMeta}>
                        <StatusText tone={STATUS_WORD[user.status].tone}>
                          {STATUS_WORD[user.status].label}
                        </StatusText>
                        {' · '}
                        {LEVEL_LABEL[user.level]}
                        {' · '}
                        {user.level === 'full' ? 'All cameras' : scopeWords(user.viewScope)}
                      </span>
                      {user.email && <span className={styles.cardMeta}>{user.email}</span>}
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          )
        ) : (
          <div className={settingsStyles.tableWrap}>
            <Table
              label="Users"
              columns={columns}
              rows={users ?? []}
              rowKey={(user) => user.id}
              empty={users === null ? (problem ? 'No list.' : 'Loading users…') : 'No users yet.'}
              selection={{
                columnKey: 'name',
                selectedKey: person?.id ?? null,
                onSelect: (id) => {
                  choose({ id });
                },
              }}
            />
          </div>
        )}
      </div>
      {panelOpen && (
        <UserPanel
          key={person?.id ?? 'new'}
          user={person}
          cameras={cameras}
          modal={phone}
          onClose={() => {
            setDirty(false);
            setOpen(null);
          }}
          onChanged={(changed) => {
            setUsers((list) =>
              list === null
                ? list
                : list.some((u) => u.id === changed.id)
                  ? list.map((u) => (u.id === changed.id ? changed : u))
                  : [...list, changed].sort((a, b) => a.name.localeCompare(b.name)),
            );
          }}
          onDeleted={(id) => {
            setUsers((list) => list?.filter((u) => u.id !== id) ?? list);
          }}
          onInvite={(invite, userName, email) => {
            setShown({ invite, userName, email });
            load();
          }}
          onDirty={setDirty}
        />
      )}
      {shown && (
        <InviteDialog
          shown={shown}
          onClose={() => {
            setShown(null);
          }}
        />
      )}
      {asking !== undefined && (
        <ConfirmDialog
          title="Discard unsaved changes?"
          confirmLabel="Discard changes"
          destructive
          onCancel={() => {
            setAsking(undefined);
          }}
          onConfirm={() => {
            setDirty(false);
            setOpen(asking);
            setAsking(undefined);
          }}
        >
          The changes in the open panel are lost.
        </ConfirmDialog>
      )}
    </div>
  );
}
