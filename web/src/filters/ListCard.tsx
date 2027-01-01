import { Plus, type LucideIcon } from 'lucide-react';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { describeError } from '../screens/errors';
import { ActionLinks } from '../components/ActionLinks';
import { Button } from '../components/Button';
import { Card } from '../components/Card';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { EmptyState } from '../components/EmptyState';
import { Icon } from '../components/Icon';
import { LoadFailure } from '../components/LoadFailure';
import type { ListMenuOption } from '../components/ListMenu';
import { MenuButton } from '../components/MenuButton';
import { useSaveFailures } from '../components/saveFailure';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { Switch } from '../components/Switch';
import { navigate } from '../navigation';
import { filterHref } from '../screens/events/eventsAddress';
import { notifyDraftOf, pausedUntilWords } from './notifyDraft';
import { NoDeviceHint } from './NoDeviceHint';
import { useFilterFollow } from './useFilterFollow';
import { useNoDevice, type DeviceLack } from './useNoDevice';
import styles from './ListCard.module.css';

export interface ListCardMember {
  id: string;
  name: string;
  /** Before the name: a face. */
  picture?: ReactNode;
  /** A muted second line: a vehicle's plates. */
  detail?: ReactNode;
}

export interface ListCardProps {
  name: string;
  /** The list's own filter, which notifies for it; none leaves out the switch and its command. */
  filterId: string | null;
  /** "3 people": left out while the list is empty, as its empty state says it. */
  size: string;
  /** What only this list has, in words ("Break between pushes: 5 min"). */
  note?: string | null;
  /** Null while they are read. */
  members: readonly ListCardMember[] | null;
  /** The members could not be read: said in their place, never as an empty list. */
  unread?: { error: unknown; onRetry: () => void } | null;
  /** Names the members for a screen reader ("On Staff"). */
  membersLabel: string;
  empty: string;
  emptyIcon: LucideIcon;
  /** Adds a member; left out for who may not. */
  add?: { label: string; onClick: () => void };
  /** Takes a member off; left out for who may not. */
  onTakeOff?: (member: ListCardMember) => Promise<void>;
  /** The list's own commands, between its filter and Delete. */
  commands?: readonly { value: string; label: string; onChoose: () => void }[];
  /** Deletes the list, after a question that says what goes with it. */
  remove?: { title: string; body: string; onConfirm: () => Promise<void> };
  /** The list's own dialogs. */
  children?: ReactNode;
}

const FILTER = 'filter';
const DELETE = 'delete';

/** Notify me about the list, switched at once: my subscription to its filter. */
function FollowSwitch({
  follow,
  lack,
}: {
  follow: ReturnType<typeof useFilterFollow>;
  /** Its notices go by push, and no device of mine is set up. */
  lack: DeviceLack | null;
}) {
  const { t } = useTranslation('core');
  const failures = useSaveFailures();
  // The moment it was opened: the pause's words do not flicker as time passes.
  const [openedAt] = useState(() => Date.now());
  const label = t('filters.notify.me');
  if (follow.state === 'gone') return <p className={styles.said}>{t('listCard.filterGone')}</p>;
  const locked = follow.subscription !== null && !follow.subscription.mayLeave;
  const paused = follow.on
    ? pausedUntilWords(t, follow.subscription?.pausedUntil ?? null, openedAt)
    : null;
  return (
    <div className={styles.follow}>
      <Switch
        label={label}
        labelPlacement="start"
        checked={follow.on}
        disabled={follow.state !== 'read' || locked}
        saveFailure={failures.of('follow')}
        onChange={(on) => {
          if (follow.busy) return;
          failures.succeed('follow');
          follow.change(on).catch((refused: unknown) => {
            failures.fail('follow', label, describeError(refused).title);
          });
        }}
      />
      {follow.state === 'failed' && (
        <Unread words={t('filters.notify.readFailed')} onRetry={follow.readAgain} />
      )}
      {paused !== null && <p className={styles.said}>{paused}</p>}
      {locked && <p className={styles.said}>{t('filters.notify.mayNotLeave')}</p>}
      <NoDeviceHint lack={lack} />
      {failures.announcer}
    </div>
  );
}

/** A part of the card that could not be read, and the way to read it again. */
function Unread({ words, onRetry }: { words: string; onRetry: () => void }) {
  const { t } = useTranslation('core');
  return (
    <p className={styles.said}>
      <span>{words}</span>
      <Button variant="link" onClick={onRetry}>
        {t('listCard.tryAgain')}
      </Button>
    </p>
  );
}

/** The cards of a screen's lists: side by side where there is room, each as high as what it holds. */
export function ListCards({ children }: { children: ReactNode }) {
  return <div className={styles.cards}>{children}</div>;
}

/**
 * A list that notifies through its own filter (a face list, a plate list): its name, how many are on
 * it, whether it notifies me, who is on it and the one way to add; everything else behind "⋯".
 */
export function ListCard({
  name,
  filterId,
  size,
  note = null,
  members,
  unread = null,
  membersLabel,
  empty,
  emptyIcon,
  add,
  onTakeOff,
  commands = [],
  remove,
  children,
}: ListCardProps) {
  const { t } = useTranslation('core');
  const [asking, setAsking] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [takingOff, setTakingOff] = useState<string | null>(null);
  const failures = useSaveFailures();
  const deletion = useSaveFailures();
  const follow = useFilterFollow(filterId);
  const hasFilter = filterId !== null && follow.state !== 'gone';
  const mine = follow.subscription;
  const push = useNoDevice(
    mine === null ? [] : [{ draft: notifyDraftOf(mine), urgency: mine.urgency }],
  );
  // What the switch says under it is known: the members are drawn once, in their place.
  const settled = filterId === null || (follow.state !== 'reading' && push.known);

  const options: ListMenuOption[] = [
    ...(hasFilter ? [{ value: FILTER, label: t('listCard.openFilter') }] : []),
    ...commands.map(({ value, label }) => ({ value, label })),
    ...(remove === undefined
      ? []
      : [{ value: DELETE, label: t('listCard.delete'), divider: true }]),
  ];
  const choose = (value: string) => {
    if (value === FILTER && filterId !== null) navigate(filterHref(filterId));
    else if (value === DELETE) {
      deletion.succeed(DELETE);
      setAsking(true);
    } else commands.find((one) => one.value === value)?.onChoose();
  };

  async function takeOff(member: ListCardMember) {
    if (onTakeOff === undefined) return;
    setTakingOff(member.id);
    failures.succeed(member.id);
    try {
      await onTakeOff(member);
    } catch (refused) {
      failures.fail(member.id, t('listCard.takeOff'), describeError(refused).title);
    } finally {
      setTakingOff(null);
    }
  }

  async function confirmDelete() {
    if (remove === undefined) return;
    deletion.succeed(DELETE);
    setDeleting(true);
    try {
      await remove.onConfirm();
      setAsking(false);
    } catch (refused) {
      deletion.fail(DELETE, t('listCard.delete'), describeError(refused).title);
      // Cancelled while it ran: the question comes back with the reason.
      setAsking(true);
    } finally {
      setDeleting(false);
    }
  }

  const isEmpty = unread === null && members !== null && members.length === 0;
  // The empty state's button leaves with it: the focus goes on to the add row, never to the page.
  const addRow = useRef<HTMLButtonElement>(null);
  const wasEmpty = useRef(isEmpty);
  useEffect(() => {
    if (wasEmpty.current && !isEmpty && document.activeElement === document.body)
      addRow.current?.focus();
    wasEmpty.current = isEmpty;
  }, [isEmpty]);
  const more = t('listCard.more', { name });
  return (
    <Card
      title={name}
      action={
        options.length > 0 && (
          <MenuButton
            label={more}
            menuLabel={more}
            options={options}
            onChoose={choose}
            rowAction
            sheet
          />
        )
      }
    >
      <div className={styles.body}>
        {(!isEmpty || note !== null) && (
          <div className={styles.facts}>
            {!isEmpty && <span>{size}</span>}
            {note !== null && <span>{note}</span>}
          </div>
        )}
        {filterId !== null && <FollowSwitch follow={follow} lack={follow.on ? push.lack : null} />}
        {unread !== null ? (
          <LoadFailure {...unread} inline>
            <Unread words={t('listCard.unread')} onRetry={unread.onRetry} />
          </LoadFailure>
        ) : members === null || !settled ? (
          <SkeletonGroup label={name}>
            <Skeleton width="60%" />
          </SkeletonGroup>
        ) : isEmpty ? (
          <EmptyState
            icon={emptyIcon}
            {...(add === undefined ? {} : { action: { ...add, icon: Plus } })}
          >
            {empty}
          </EmptyState>
        ) : (
          <div>
            <ul className={styles.members} aria-label={membersLabel}>
              {members.map((member) => (
                <li key={member.id} className={styles.member}>
                  {member.picture}
                  <span className={styles.who}>
                    <span>{member.name}</span>
                    {member.detail !== undefined && (
                      <span className={styles.detail}>{member.detail}</span>
                    )}
                  </span>
                  {onTakeOff !== undefined && (
                    <ActionLinks>
                      <Button
                        variant="link"
                        busy={takingOff === member.id}
                        saveFailure={failures.of(member.id)}
                        aria-label={t('listCard.takeOffNamed', { name: member.name })}
                        onClick={() => void takeOff(member)}
                      >
                        {t('listCard.takeOff')}
                      </Button>
                    </ActionLinks>
                  )}
                </li>
              ))}
            </ul>
            {add !== undefined && (
              <div className={styles.addRow}>
                <ActionLinks>
                  <Button variant="link" ref={addRow} onClick={add.onClick}>
                    <Icon icon={Plus} size="sm" /> {add.label}
                  </Button>
                </ActionLinks>
              </div>
            )}
          </div>
        )}
      </div>
      {failures.announcer}
      {asking && remove !== undefined && (
        <ConfirmDialog
          title={remove.title}
          confirmLabel={t('listCard.delete')}
          destructive
          busy={deleting}
          saveFailure={deletion.of(DELETE)}
          onConfirm={() => void confirmDelete()}
          onCancel={() => {
            setAsking(false);
          }}
        >
          {remove.body}
          {deletion.announcer}
        </ConfirmDialog>
      )}
      {children}
    </Card>
  );
}
