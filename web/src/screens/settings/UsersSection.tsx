import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Avatar } from '../../components/Avatar';
import { Plus, Users as UsersIcon } from 'lucide-react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { Invite, UserSummary } from '../../api/types';
import { StatusText, type StatusWordTone } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { CopyButton } from '../../components/CopyButton';
import { EmptyState } from '../../components/EmptyState';
import { Modal, ModalActions } from '../../components/Modal';
import { NameChip } from '../../components/NameChip';
import { SettingNote } from '../../components/SettingRow';
import { Table, type TableColumn } from '../../components/Table';
import { TextInput } from '../../components/TextInput';
import { TitleCount } from '../../components/TitleCount';
import { formatDateTime } from '../../time/boxTime';
import { PHONE_QUERY, useMediaQuery, usePanelDocks } from '../../components/useMediaQuery';
import { describeError } from '../errors';
import { formatDay, formatLastEvent } from '../format';
import { useNow } from '../useNow';
import settingsStyles from './settings.module.css';
import { LEVEL_LABEL } from './PermissionTree';
import { scopeWords } from './ScopeField';
import styles from './users.module.css';
import { UserPanel } from './UserPanel';
import type { PanelChanges } from './userRights';
import { useCameraNames } from './useCameraNames';

const STATUS_WORD: Readonly<
  Record<UserSummary['status'], { label: string; tone: StatusWordTone }>
> = {
  active: { label: 'Active', tone: 'success' },
  invited: { label: 'Invited', tone: 'info' },
  disabled: { label: 'Disabled', tone: 'muted' },
};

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
  const { invite, userName, email } = shown;

  return (
    <Modal title="Invite link" onClose={onClose}>
      <p>
        Pass this link on to <NameChip name={userName} />. They open it to choose a password. It
        works once, until {expires(invite.expiresAt)}.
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
        <CopyButton
          variant="primary"
          text={invite.link}
          target={field}
          aria-label="Copy invite link"
        />
      </div>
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

/** What a panel was opened for: each opening is an object of its own, so that a late answer knows its panel. */
type Target = { id: string } | { id: null };

/** The panel that is open, and whether it holds unsaved changes. */
interface OpenPanel {
  target: Target;
  dirty: boolean;
  /** What is changed in it from the start: the rest of a panel that made its user meanwhile. */
  starts?: PanelChanges;
}

/**
 * Settings › Users & Access: everyone who can sign in, as a dense table (cards on a phone). A row
 * opens the person's panel; "Add user" opens an empty one. For administrators only: anyone else
 * is shown nothing, and the server refuses the calls anyway.
 */
export function UsersSection({ onDirty }: { onDirty?: (dirty: boolean) => void } = {}) {
  const api = useApi();
  const { isAdmin } = usePermissions();
  const phone = useMediaQuery(PHONE_QUERY);
  const docks = usePanelDocks();
  const now = useNow(30_000);
  const cameras = useCameraNames(isAdmin);
  const [users, setUsers] = useState<UserSummary[] | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [panel, setPanel] = useState<OpenPanel | null>(null);
  const open = panel?.target ?? null;
  const dirty = panel?.dirty ?? false;
  /** What the server refused to a user whose panel is gone. */
  const [refusedLate, setRefusedLate] = useState<string | null>(null);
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
  const [asking, setAsking] = useState<Target | null>(null);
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

  function show(target: Target) {
    setRefusedLate(null);
    setPanel({ target, dirty: false });
  }

  /** Opens a panel; with unsaved changes in the one open, asks first. */
  function choose(target: Target) {
    if (open !== null && target.id === open.id) return;
    if (dirty) setAsking(target);
    else show(target);
  }

  /**
   * Changes the panel opened for `target`, and no other: what a panel asked the server may be
   * answered after another one took its place.
   */
  function changeOwn(target: Target, next: (now: OpenPanel) => OpenPanel | null) {
    setPanel((now) => (now?.target === target ? next(now) : now));
  }

  const person =
    open !== null && open.id !== null ? (users?.find((u) => u.id === open.id) ?? null) : null;
  const panelFor = open !== null && (open.id === null || person !== null) ? open : null;
  const panelOpen = panelFor !== null;

  if (!isAdmin) return null;

  return (
    <div className={panelOpen && docks ? settingsStyles.dockedRoom : undefined}>
      <div className={styles.stackGap}>
        <div className={styles.listHead}>
          <h3 className={styles.listTitle}>
            <TitleCount title="Users" {...(users !== null ? { count: users.length } : {})} />
          </h3>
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
                choose({ id: null });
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
              choose({ id: null });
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
        {/* A panel over the page hides it: it is said once that is closed. */}
        {refusedLate !== null && (docks || !panelOpen) && (
          <p role="alert" className={styles.danger}>
            {refusedLate}
          </p>
        )}
        {phone ? (
          users === null ? (
            // A first load shows nothing (README rule 24); a failed one says so above and here.
            problem !== null && <SettingNote>No list.</SettingNote>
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
                        {', '}
                        {LEVEL_LABEL[user.level]}
                        {', '}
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
              empty={
                users === null ? (
                  problem !== null ? (
                    'No list.'
                  ) : null
                ) : (
                  <EmptyState icon={UsersIcon}>No users yet</EmptyState>
                )
              }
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
      {panelFor !== null && (
        <UserPanel
          key={person?.id ?? 'new'}
          user={person}
          cameras={cameras}
          modal={!docks}
          onClose={() => {
            changeOwn(panelFor, () => null);
          }}
          starts={panel?.starts}
          onMade={(made, starts) => {
            changeOwn(panelFor, () => ({
              target: { id: made.id },
              dirty: Object.keys(starts).length > 0,
              starts,
            }));
          }}
          onRefusedLate={setRefusedLate}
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
            // Any panel of theirs goes with them, also one that was opened again since.
            setPanel((now) => (now?.target.id === id ? null : now));
          }}
          onInvite={(invite, userName, email) => {
            setShown({ invite, userName, email });
            load();
          }}
          onDirty={(next) => {
            changeOwn(panelFor, (now) => ({ ...now, dirty: next }));
          }}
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
      {asking !== null && (
        <ConfirmDialog
          title="Discard unsaved changes?"
          confirmLabel="Discard changes"
          destructive
          onCancel={() => {
            setAsking(null);
          }}
          onConfirm={() => {
            show(asking);
            setAsking(null);
          }}
        >
          The changes in the open panel are lost.
        </ConfirmDialog>
      )}
    </div>
  );
}
