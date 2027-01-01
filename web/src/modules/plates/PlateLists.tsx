import { Plus } from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { PlateList, PlateListMember } from '../../api/types';
import { Button } from '../../components/Button';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { SavingFields } from '../../components/SavingFields';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { TextInput } from '../../components/TextInput';
import { KIND_ICONS } from '../../events/EventGlyph';
import { ListCard, ListCards } from '../../filters/ListCard';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { fieldRefusal, reasonOf } from './refusals';
import { usePlatesAccess } from './access';
import readStyles from './plateReads.module.css';
import styles from './plates.module.css';

/** The names "New list" suggests, the ones not taken yet. */
const SUGGESTED = ['Blacklist', 'VIP', 'Staff'] as const;

/**
 * A name asked in a short dialog, for a new list or a list's new name. Its button is busy while the
 * box answers and the dialog closes on success; a refused name is said under it, any other
 * refusal marked on the button (README rule 23).
 */
function NameDialog({
  title,
  initial = '',
  action,
  suggestions = [],
  onSave,
  onClose,
}: {
  title: string;
  initial?: string;
  action: string;
  suggestions?: readonly string[];
  onSave: (name: string) => Promise<void>;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const [name, setName] = useState(initial);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();

  async function save() {
    if (busy) return;
    if (name.trim() === '') {
      setError(t('plates.nameIt'));
      return;
    }
    setError(null);
    failures.succeed('save');
    setBusy(true);
    try {
      await onSave(name.trim());
    } catch (refused) {
      setBusy(false);
      const field = fieldRefusal(refused, 'name');
      if (field !== null) setError(field);
      else failures.fail('save', action, reasonOf(refused));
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
        <SavingFields busy={busy}>
          <TextInput
            label={t('plates.name')}
            value={name}
            maxLength={64}
            error={error ?? undefined}
            onChange={(event) => {
              setName(event.target.value);
            }}
          />
          {suggestions.length > 0 && (
            <div className={styles.suggestions} role="group" aria-label={t('plates.suggestions')}>
              <span className={readStyles.meta}>{t('plates.suggestions')}</span>
              {suggestions.map((suggestion) => (
                <Button
                  key={suggestion}
                  variant="link"
                  onClick={() => {
                    setName(suggestion);
                    setError(null);
                  }}
                >
                  {suggestion}
                </Button>
              ))}
            </div>
          )}
        </SavingFields>
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('plates.cancel')}
          </Button>
          <Button
            block
            variant="primary"
            type="submit"
            busy={busy}
            saveFailure={failures.of('save')}
          >
            {action}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

/** A plate (and a name for a vehicle not known yet) put on a list. */
function AddPlateDialog({
  list,
  onAdded,
  onClose,
}: {
  list: PlateList;
  onAdded: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [text, setText] = useState('');
  const [vehicleName, setVehicleName] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();
  const title = t('plates.addPlateTo', { list: list.name });

  async function add() {
    if (busy) return;
    if (text.trim() === '') {
      setError(t('plates.plateIt'));
      return;
    }
    setError(null);
    failures.succeed('add');
    setBusy(true);
    try {
      await api.addPlateListMember(list.id, {
        text: text.trim(),
        ...(vehicleName.trim() === '' ? {} : { vehicleName: vehicleName.trim() }),
      });
      onAdded();
    } catch (refused) {
      setBusy(false);
      const field = fieldRefusal(refused, 'text');
      if (field !== null) setError(field);
      else failures.fail('add', t('plates.add'), reasonOf(refused));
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
        <SavingFields busy={busy}>
          <TextInput
            label={t('plates.plate')}
            value={text}
            maxLength={16}
            placeholder={t('plates.plateHint')}
            error={error ?? undefined}
            onChange={(event) => {
              setText(event.target.value);
            }}
          />
          <TextInput
            label={t('plates.vehicleName')}
            value={vehicleName}
            maxLength={64}
            placeholder={t('plates.vehicleNameHint')}
            onChange={(event) => {
              setVehicleName(event.target.value);
            }}
          />
        </SavingFields>
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('plates.cancel')}
          </Button>
          <Button
            block
            variant="primary"
            type="submit"
            busy={busy}
            saveFailure={failures.of('add')}
          >
            {t('plates.add')}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

/** One list: its vehicles, whether it notifies me, and a plates manager's changes. */
function PlateListCard({ list, onChanged }: { list: PlateList; onChanged: () => void }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = usePlatesAccess();
  const [members, setMembers] = useState<PlateListMember[] | null>(null);
  const [unread, setUnread] = useState<unknown>(null);
  const [renaming, setRenaming] = useState(false);
  const [adding, setAdding] = useState(false);
  const [round, setRound] = useState(0);

  useEffect(() => {
    let alive = true;
    api.listPlateListMembers(list.id).then(
      (found) => {
        if (!alive) return;
        setMembers(found);
        setUnread(null);
      },
      (refused: unknown) => {
        if (alive) setUnread(refused);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, list.id, list.memberCount, round]);

  return (
    <ListCard
      name={list.name}
      filterId={list.ruleId}
      size={t('plates.vehicles', { count: list.memberCount })}
      members={
        members?.map((member) => ({
          id: member.identityId,
          name: member.name ?? member.texts[0] ?? '',
          detail: <span className={styles.plateTexts}>{member.texts.join(', ')}</span>,
        })) ?? null
      }
      unread={
        unread === null
          ? null
          : {
              error: unread,
              onRetry: () => {
                setRound((was) => was + 1);
              },
            }
      }
      membersLabel={t('plates.onList', { list: list.name })}
      empty={t('plates.emptyList')}
      emptyIcon={KIND_ICONS.plate}
      {...(canManage && {
        add: {
          label: t('plates.addPlate'),
          onClick: () => {
            setAdding(true);
          },
        },
        onTakeOff: async (member) => {
          await api.removePlateListMember(list.id, member.id);
          setRound((was) => was + 1);
          onChanged();
        },
        commands: [
          {
            value: 'rename',
            label: t('plates.rename'),
            onChoose: () => {
              setRenaming(true);
            },
          },
        ],
        remove: {
          title: t('plates.deleteNamed', { name: list.name }),
          body: t('plates.deleteList'),
          onConfirm: async () => {
            await api.deletePlateList(list.id);
            onChanged();
          },
        },
      })}
    >
      {renaming && (
        <NameDialog
          title={t('plates.renameNamed', { name: list.name })}
          initial={list.name}
          action={t('plates.save')}
          onSave={async (name) => {
            await api.savePlateList(list.id, { name });
            setRenaming(false);
            onChanged();
          }}
          onClose={() => {
            setRenaming(false);
          }}
        />
      )}
      {adding && (
        <AddPlateDialog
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
    </ListCard>
  );
}

/**
 * The Lists tab (who views plates reads it, who manages them changes it): each list with its
 * vehicles and the filter it was born with, which alerts for it; "New list"
 * suggests Blacklist, VIP and Staff.
 */
export function PlateLists() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = usePlatesAccess();
  const [lists, setLists] = useState<PlateList[] | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [making, setMaking] = useState(false);
  const [round, setRound] = useState(0);
  const changed = useCallback(() => {
    setRound((was) => was + 1);
  }, []);

  useEffect(() => {
    let alive = true;
    api.listPlateLists().then(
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
        <div className={styles.head}>
          <Button
            variant="primary"
            onClick={() => {
              setMaking(true);
            }}
          >
            <Icon icon={Plus} size="sm" /> {t('plates.newList')}
          </Button>
        </div>
      )}
      {failure !== null && <ErrorAlert>{failure}</ErrorAlert>}
      {lists === null && failure === null && (
        <SkeletonGroup label={t('plates.listsTab')}>
          <Skeleton shape="block" height={96} />
        </SkeletonGroup>
      )}
      {lists !== null &&
        (lists.length === 0 ? (
          <EmptyState icon={KIND_ICONS.plate}>{t('plates.noLists')}</EmptyState>
        ) : (
          <ListCards>
            {lists.map((list) => (
              <PlateListCard key={list.id} list={list} onChanged={changed} />
            ))}
          </ListCards>
        ))}
      {making && (
        <NameDialog
          title={t('plates.newList')}
          action={t('plates.create')}
          suggestions={SUGGESTED.filter((name) => !taken.has(name.toLowerCase()))}
          onSave={async (name) => {
            await api.createPlateList({ name });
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
