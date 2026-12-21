import { Plus } from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { FaceIdentitySummary, FaceList, FaceListMember } from '../../api/types';
import { Button } from '../../components/Button';
import { Card } from '../../components/Card';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { DurationField, formatDuration } from '../../components/DurationField';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { Select } from '../../components/Select';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { KIND_ICONS } from '../../events/EventGlyph';
import { filterHref } from '../../screens/events/eventsAddress';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { useFacesAccess } from './access';
import { FacePicture, NameDialog, fieldRefusal, reasonOf } from './parts';
import pageStyles from './facesPage.module.css';
import styles from './faces.module.css';

/** The names "New list" suggests, the ones not taken yet (as the plate lists'). */
const SUGGESTED = ['Blacklist', 'VIP', 'Staff'] as const;

/** An enrolled person put on a list, picked from the people not on it yet. */
function AddPersonDialog({
  list,
  onAdded,
  onClose,
}: {
  list: FaceList;
  onAdded: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [people, setPeople] = useState<FaceIdentitySummary[] | null>(null);
  const [picked, setPicked] = useState('');
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();
  const title = t('faces.addPersonTo', { list: list.name });

  useEffect(() => {
    let alive = true;
    api.listFaceIdentities().then(
      (found) => {
        if (!alive) return;
        const off = found.filter((one) => !one.lists.some((on) => on.id === list.id));
        setPeople(off);
        setPicked(off[0]?.id ?? '');
      },
      () => {
        if (alive) setPeople([]);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, list.id]);

  async function add() {
    if (busy || picked === '') return;
    failures.succeed('add');
    setBusy(true);
    try {
      await api.addFaceListMember(list.id, { identityId: picked });
      onAdded();
    } catch (refused) {
      setBusy(false);
      // A refusal, the person's own (gone meanwhile) or any other, is marked on Add.
      failures.fail(
        'add',
        t('faces.add'),
        fieldRefusal(refused, 'identityId') ?? reasonOf(refused),
      );
    }
  }

  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          void add();
        }}
      >
        {people === null ? (
          <SkeletonGroup label={t('faces.person')}>
            <Skeleton width="60%" />
          </SkeletonGroup>
        ) : people.length === 0 ? (
          <p className={pageStyles.hint}>{t('faces.noOneToAdd')}</p>
        ) : (
          <Select
            label={t('faces.person')}
            options={people.map((one) => ({ value: one.id, label: one.name }))}
            value={picked}
            onChange={(event) => {
              setPicked(event.target.value);
            }}
          />
        )}
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('faces.cancel')}
          </Button>
          <Button
            block
            variant="primary"
            type="submit"
            disabled={picked === ''}
            busy={busy}
            saveFailure={failures.of('add')}
          >
            {t('faces.add')}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

/** The longest break a list may have, the catalogue's (`SettingLimits.MaxFaceListCooldown`, a day). */
const MAX_BREAK_SECONDS = 86_400;

/**
 * A list's own break between pushes about one person on one camera: a duration, or
 * empty to follow Bullseye's setting (`faces.list_cooldown`). Saved on its button, which closes the
 * dialog on success; a refusal is marked on the button too.
 */
function BreakDialog({
  list,
  onSaved,
  onClose,
}: {
  list: FaceList;
  onSaved: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [seconds, setSeconds] = useState<number | null>(list.cooldownSeconds);
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();
  const title = t('faces.breakTitle', { list: list.name });
  const invalid = seconds !== null && (seconds < 0 || seconds > MAX_BREAK_SECONDS);

  async function save() {
    if (busy || invalid) return;
    failures.succeed('save');
    setBusy(true);
    try {
      await api.saveFaceListCooldown(list.id, { seconds });
      onSaved();
    } catch (refused) {
      setBusy(false);
      failures.fail('save', t('faces.save'), fieldRefusal(refused, 'seconds') ?? reasonOf(refused));
    }
  }

  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          void save();
        }}
      >
        <p className={pageStyles.hint}>{t('faces.breakHint')}</p>
        <DurationField
          label={t('faces.breakField')}
          seconds={seconds}
          onChange={setSeconds}
          min={0}
          max={MAX_BREAK_SECONDS}
          emptyMeans={t('faces.breakEmpty')}
          invalid={invalid}
        />
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('faces.cancel')}
          </Button>
          <Button
            block
            variant="primary"
            type="submit"
            disabled={invalid || seconds === list.cooldownSeconds}
            busy={busy}
            saveFailure={failures.of('save')}
          >
            {t('faces.save')}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

/** One list: its people, its filter, its break between pushes, and a faces manager's changes. */
function ListCard({ list, onChanged }: { list: FaceList; onChanged: () => void }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const [members, setMembers] = useState<FaceListMember[] | null>(null);
  const [renaming, setRenaming] = useState(false);
  const [adding, setAdding] = useState(false);
  const [breaking, setBreaking] = useState(false);
  const [removing, setRemoving] = useState<string | null>(null);
  const [round, setRound] = useState(0);
  const failures = useSaveFailures();

  useEffect(() => {
    let alive = true;
    api.listFaceListMembers(list.id).then(
      (found) => {
        if (alive) setMembers(found);
      },
      () => {
        if (alive) setMembers([]);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, list.id, list.memberCount, round]);

  async function remove(member: FaceListMember) {
    setRemoving(member.identityId);
    failures.succeed(member.identityId);
    try {
      await api.removeFaceListMember(list.id, member.identityId);
      setRound((was) => was + 1);
      onChanged();
    } catch (refused) {
      failures.fail(member.identityId, t('faces.takeOff'), reasonOf(refused));
    } finally {
      setRemoving(null);
    }
  }

  return (
    <Card
      title={list.name}
      action={
        canManage && (
          <span className={pageStyles.actions}>
            <Button
              variant="link"
              onClick={() => {
                setRenaming(true);
              }}
            >
              {t('faces.rename')}
            </Button>
            <ConfirmAction
              label={t('faces.delete')}
              title={t('faces.deleteNamed', { name: list.name })}
              confirmLabel={t('faces.delete')}
              destructive
              saveFailure={failures.of('delete')}
              onConfirm={async () => {
                failures.succeed('delete');
                try {
                  await api.deleteFaceList(list.id);
                  onChanged();
                } catch (refused) {
                  failures.fail('delete', t('faces.delete'), reasonOf(refused));
                }
              }}
            >
              {t('faces.deleteList')}
            </ConfirmAction>
          </span>
        )
      }
    >
      <p className={pageStyles.facts}>
        <span>{t('faces.people', { count: list.memberCount })}</span>
        {list.ruleId !== null && <a href={filterHref(list.ruleId)}>{t('faces.openFilter')}</a>}
      </p>
      <p className={pageStyles.facts}>
        <span>
          {list.cooldownSeconds === null
            ? t('faces.breakFollows')
            : list.cooldownSeconds === 0
              ? t('faces.breakNone')
              : t('faces.breakOwn', { duration: formatDuration(list.cooldownSeconds) })}
        </span>
        {canManage && (
          <Button
            variant="link"
            onClick={() => {
              setBreaking(true);
            }}
          >
            {t('faces.changeBreak')}
          </Button>
        )}
      </p>
      {members === null ? (
        <SkeletonGroup label={list.name}>
          <Skeleton width="60%" />
        </SkeletonGroup>
      ) : (
        members.length > 0 && (
          <ul className={pageStyles.members} aria-label={t('faces.onList', { list: list.name })}>
            {members.map((member) => (
              <li key={member.identityId} className={pageStyles.member}>
                <FacePicture
                  className={pageStyles.memberFace}
                  url={member.cropUrl}
                  who={t('faces.sampleOf', { name: member.name })}
                  when=""
                />
                <span className={pageStyles.memberName}>{member.name}</span>
                {canManage && (
                  <Button
                    variant="link"
                    busy={removing === member.identityId}
                    saveFailure={failures.of(member.identityId)}
                    aria-label={t('faces.takeOffNamed', { name: member.name })}
                    onClick={() => void remove(member)}
                  >
                    {t('faces.takeOff')}
                  </Button>
                )}
              </li>
            ))}
          </ul>
        )
      )}
      {canManage && (
        <Button
          className={styles.cardAction}
          onClick={() => {
            setAdding(true);
          }}
        >
          <Icon icon={Plus} size="sm" /> {t('faces.addPerson')}
        </Button>
      )}
      {failures.announcer}
      {renaming && (
        <NameDialog
          title={t('faces.renameNamed', { name: list.name })}
          initial={list.name}
          action={t('faces.save')}
          onSave={async (name) => {
            await api.saveFaceList(list.id, { name });
            setRenaming(false);
            onChanged();
          }}
          onClose={() => {
            setRenaming(false);
          }}
        />
      )}
      {breaking && (
        <BreakDialog
          list={list}
          onSaved={() => {
            setBreaking(false);
            onChanged();
          }}
          onClose={() => {
            setBreaking(false);
          }}
        />
      )}
      {adding && (
        <AddPersonDialog
          list={list}
          onAdded={() => {
            setAdding(false);
            setRound((was) => was + 1);
            onChanged();
          }}
          onClose={() => {
            setAdding(false);
          }}
        />
      )}
    </Card>
  );
}

/**
 * The Lists tab (the faces feature: view reads, manage changes): each face list with its people and the filter it was born with,
 * which alerts for it once list matches are wired. Removing someone from a list keeps
 * them enrolled.
 */
export function FaceLists() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const [lists, setLists] = useState<FaceList[] | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [making, setMaking] = useState(false);
  const [round, setRound] = useState(0);
  const changed = useCallback(() => {
    setRound((was) => was + 1);
  }, []);

  useEffect(() => {
    let alive = true;
    api.listFaceLists().then(
      (found) => {
        if (!alive) return;
        setLists(found);
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure(reasonOf(error));
      },
    );
    return () => {
      alive = false;
    };
  }, [api, round]);

  const taken = new Set((lists ?? []).map((list) => list.name.toLowerCase()));

  return (
    <>
      {canManage && (
        <div className={pageStyles.head}>
          <Button
            variant="primary"
            onClick={() => {
              setMaking(true);
            }}
          >
            <Icon icon={Plus} size="sm" /> {t('faces.newList')}
          </Button>
        </div>
      )}
      {failure !== null && <ErrorAlert>{failure}</ErrorAlert>}
      {lists === null && failure === null && (
        <SkeletonGroup label={t('faces.listsTab')}>
          <Skeleton shape="block" height={96} />
        </SkeletonGroup>
      )}
      {lists !== null &&
        (lists.length === 0 ? (
          <EmptyState icon={KIND_ICONS.face}>{t('faces.noLists')}</EmptyState>
        ) : (
          <div className={pageStyles.cards}>
            {lists.map((list) => (
              <ListCard key={list.id} list={list} onChanged={changed} />
            ))}
          </div>
        ))}
      {making && (
        <NameDialog
          title={t('faces.newList')}
          action={t('faces.create')}
          suggestions={SUGGESTED.filter((name) => !taken.has(name.toLowerCase()))}
          onSave={async (name) => {
            await api.createFaceList({ name });
            setMaking(false);
            changed();
          }}
          onClose={() => {
            setMaking(false);
          }}
        />
      )}
    </>
  );
}
