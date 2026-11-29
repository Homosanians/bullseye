import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { PROBLEM_FACE_GROUP_LINKED, type FaceGroupResolve, type FaceList } from '../../api/types';
import { Button } from '../../components/Button';
import { CheckboxTree } from '../../components/CheckboxTree';
import { LoadFailure } from '../../components/LoadFailure';
import { useSaveFailures } from '../../components/saveFailure';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { describeError } from '../../screens/errors';
import { NameDialog, reasonOf } from './parts';
import styles from './faces.module.css';

/** What the dialog asks Bullseye: a name, the lists, and the answer to a link once asked. */
export interface FaceNaming {
  name: string;
  listIds: string[];
  resolve?: FaceGroupResolve;
  /** With `addToExisting`: the person the manager confirmed, so a link that moved asks again. */
  identityId?: string;
}

/**
 * Enrols faces as a person once (1h D9, Task 13): a group of unknown faces named, or one face added
 * to a list. It asks a name and the face lists to put the person on (a `CheckboxTree`, none
 * ticked); its button is busy while Bullseye answers and the dialog closes on success. When
 * Bullseye says the faces look like someone enrolled (409, `linkedPerson`, PR 469), the dialog says
 * so and asks: Add to them, or Make a new person, each busy and refused on itself; never added to
 * them silently.
 */
export function NameFaceDialog({
  title,
  action,
  suggestions,
  submit,
  onDone,
  onClose,
}: {
  title: string;
  action: string;
  /** Names to offer under the field (the person the face names). */
  suggestions?: readonly string[];
  submit: (naming: FaceNaming) => Promise<unknown>;
  onDone: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [lists, setLists] = useState<FaceList[]>([]);
  const [ticked, setTicked] = useState<ReadonlySet<string>>(new Set());
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [round, setRound] = useState(0);
  const [linked, setLinked] = useState<{ id: string; name: string; asked: string } | null>(null);
  const [resolving, setResolving] = useState<FaceGroupResolve | null>(null);
  const answers = useSaveFailures();

  useEffect(() => {
    let alive = true;
    api.listFaceLists().then(
      (found) => {
        if (!alive) return;
        setLists(found);
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure({ error });
      },
    );
    return () => {
      alive = false;
    };
  }, [api, round]);

  const chosen = () => lists.filter((list) => ticked.has(list.id)).map((list) => list.id);

  async function resolve(how: FaceGroupResolve, label: string) {
    if (linked === null || resolving !== null) return;
    answers.succeed(how);
    setResolving(how);
    try {
      await submit({
        name: linked.asked,
        listIds: chosen(),
        resolve: how,
        ...(how === 'addToExisting' ? { identityId: linked.id } : {}),
      });
      onDone();
    } catch (refused) {
      setResolving(null);
      answers.fail(how, label, reasonOf(refused));
    }
  }

  const addTo = linked === null ? '' : t('faces.addTo', { name: linked.name });
  return (
    <NameDialog
      title={title}
      action={action}
      placeholder={t('faces.nameHint')}
      {...(suggestions === undefined ? {} : { suggestions })}
      onSave={async (name) => {
        try {
          await submit({ name, listIds: chosen() });
        } catch (refused) {
          const person =
            refused instanceof ApiError && refused.problem.type === PROBLEM_FACE_GROUP_LINKED
              ? refused.problem.linkedPerson
              : undefined;
          if (person === undefined) throw refused;
          setLinked({ ...person, asked: name });
          return 'ask';
        }
        onDone();
      }}
      onClose={onClose}
      {...(linked === null
        ? {}
        : {
            actions: (
              <>
                <Button
                  block
                  busy={resolving === 'newPerson'}
                  saveFailure={answers.of('newPerson')}
                  onClick={() => void resolve('newPerson', t('faces.makeNew'))}
                >
                  {t('faces.makeNew')}
                </Button>
                <Button
                  block
                  variant="primary"
                  busy={resolving === 'addToExisting'}
                  saveFailure={answers.of('addToExisting')}
                  onClick={() => void resolve('addToExisting', addTo)}
                >
                  {addTo}
                </Button>
              </>
            ),
          })}
    >
      {failure !== null && (
        <LoadFailure
          inline
          error={failure.error}
          onRetry={() => {
            setFailure(null);
            setRound((was) => was + 1);
          }}
        >
          <ErrorAlert>{describeError(failure.error).title}</ErrorAlert>
        </LoadFailure>
      )}
      {failure === null && lists.length > 0 && (
        <div className={styles.nameLists}>
          <span className={styles.meta} aria-hidden="true">
            {t('faces.nameLists')}
          </span>
          <CheckboxTree
            label={t('faces.nameLists')}
            items={lists.map((list) => ({ id: list.id, label: list.name }))}
            checked={ticked}
            onChange={setTicked}
          />
        </div>
      )}
      {linked !== null && (
        <p className={styles.hint}>{t('faces.looksLike', { name: linked.name })}</p>
      )}
      {answers.announcer}
    </NameDialog>
  );
}
