import { Plus, type LucideIcon } from 'lucide-react';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { describeError } from '../screens/errors';
import { Button } from '../components/Button';
import { Card } from '../components/Card';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { EmptyState } from '../components/EmptyState';
import { Icon } from '../components/Icon';
import type { ListMenuOption } from '../components/ListMenu';
import { MenuButton } from '../components/MenuButton';
import { useSaveFailures } from '../components/saveFailure';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { Switch } from '../components/Switch';
import { filterHref } from '../screens/events/eventsAddress';
import { pausedUntilWords } from './SubscriptionFields';
import { useFollow } from './useFollow';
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
function FollowSwitch({ filterId }: { filterId: string }) {
  const { t } = useTranslation('core');
  const follow = useFollow(filterId);
  const failures = useSaveFailures();
  // The moment it was opened: the pause's words do not flicker as time passes.
  const [openedAt] = useState(() => Date.now());
  const label = t('filters.notify.me');
  const locked = follow.subscription !== null && !follow.subscription.mayLeave;
  const paused = pausedUntilWords(t, follow.subscription?.pausedUntil ?? null, openedAt);
  const said = follow.failed
    ? t('filters.notify.readFailed')
    : locked
      ? t('filters.notify.mayNotLeave')
      : follow.on
        ? paused
        : null;
  return (
    <div className={styles.follow}>
      <Switch
        label={label}
        labelPlacement="start"
        checked={follow.on}
        disabled={!follow.loaded || follow.failed || locked}
        saveFailure={failures.of('follow')}
        onChange={(on) => {
          if (follow.busy) return;
          failures.succeed('follow');
          follow.change(on).catch((refused: unknown) => {
            failures.fail('follow', label, describeError(refused).title);
          });
        }}
      />
      {said !== null && <p className={styles.said}>{said}</p>}
      {failures.announcer}
    </div>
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

  const options: ListMenuOption[] = [
    ...(filterId === null ? [] : [{ value: FILTER, label: t('listCard.openFilter') }]),
    ...commands.map(({ value, label }) => ({ value, label })),
    ...(remove === undefined
      ? []
      : [{ value: DELETE, label: t('listCard.delete'), divider: true }]),
  ];
  const choose = (value: string) => {
    if (value === FILTER && filterId !== null) window.location.hash = filterHref(filterId);
    else if (value === DELETE) setAsking(true);
    else commands.find((one) => one.value === value)?.onChoose();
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
    failures.succeed(DELETE);
    setDeleting(true);
    try {
      await remove.onConfirm();
      setAsking(false);
    } catch (refused) {
      failures.fail(DELETE, t('listCard.delete'), describeError(refused).title);
    } finally {
      setDeleting(false);
    }
  }

  const isEmpty = members !== null && members.length === 0;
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
        {filterId !== null && <FollowSwitch filterId={filterId} />}
        {members === null ? (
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
                    <Button
                      variant="link"
                      busy={takingOff === member.id}
                      saveFailure={failures.of(member.id)}
                      aria-label={t('listCard.takeOffNamed', { name: member.name })}
                      onClick={() => void takeOff(member)}
                    >
                      {t('listCard.takeOff')}
                    </Button>
                  )}
                </li>
              ))}
            </ul>
            {add !== undefined && (
              <div className={styles.addRow}>
                <Button variant="link" onClick={add.onClick}>
                  <Icon icon={Plus} size="sm" /> {add.label}
                </Button>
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
          saveFailure={failures.of(DELETE)}
          onConfirm={() => void confirmDelete()}
          onCancel={() => {
            setAsking(false);
          }}
        >
          {remove.body}
        </ConfirmDialog>
      )}
      {children}
    </Card>
  );
}
