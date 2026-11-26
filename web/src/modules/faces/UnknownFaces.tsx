import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import {
  PROBLEM_FACE_GROUP_LINKED,
  type FaceGroupResolve,
  type FaceList,
  type UnknownFaceGroup,
} from '../../api/types';
import { Button } from '../../components/Button';
import { useSaveFailures } from '../../components/saveFailure';
import { CheckboxTree } from '../../components/CheckboxTree';
import { EmptyState } from '../../components/EmptyState';
import { InfoTip } from '../../components/InfoTip';
import { LoadFailure } from '../../components/LoadFailure';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { KIND_ICONS } from '../../events/EventGlyph';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { describeError } from '../../screens/errors';
import { useCameraNames } from '../../screens/settings/useCameraNames';
import { formatDate } from '../../time/boxTime';
import { useFacesAccess } from './access';
import { FacePicture, NameDialog, reasonOf } from './parts';
import styles from './faces.module.css';

/**
 * Names a group of unknown faces once (1h D9): a name, and the face lists the new person goes on
 * (a `CheckboxTree`, none ticked). Name is busy while Bullseye answers and the dialog closes on
 * success; the group is then gone, its best faces the person's samples. When Bullseye says the
 * group looks like someone enrolled (409, `linkedPerson`), the dialog says so and asks: Add to
 * them, or Make a new person, each busy and refused on itself; never named silently as them.
 */
function NameGroupDialog({
  group,
  onNamed,
  onClose,
}: {
  group: UnknownFaceGroup;
  onNamed: () => void;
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
      await api.nameFaceGroup(group.id, { name: linked.asked, listIds: chosen(), resolve: how });
      onNamed();
    } catch (refused) {
      setResolving(null);
      answers.fail(how, label, reasonOf(refused));
    }
  }

  const addTo = linked === null ? '' : t('faces.addTo', { name: linked.name });
  return (
    <NameDialog
      title={t('faces.nameGroup')}
      action={t('faces.nameAction')}
      placeholder={t('faces.nameHint')}
      onSave={async (name) => {
        try {
          await api.nameFaceGroup(group.id, { name, listIds: chosen() });
        } catch (refused) {
          const person =
            refused instanceof ApiError && refused.problem.type === PROBLEM_FACE_GROUP_LINKED
              ? refused.problem.linkedPerson
              : undefined;
          if (person === undefined) throw refused;
          setLinked({ ...person, asked: name });
          return 'ask';
        }
        onNamed();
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

/**
 * One group of unknown faces (design-system/components.md › Unknown face groups): its best face,
 * how many times it was seen, from when to when and on which cameras, and a manager's Name this
 * person. A group is never a person until named.
 */
function GroupTile({
  group,
  cameraNames,
  canName,
  onName,
}: {
  group: UnknownFaceGroup;
  cameraNames: string;
  canName: boolean;
  onName: () => void;
}) {
  const { t } = useTranslation('core');
  const first = formatDate(group.firstAt);
  const last = formatDate(group.lastAt);
  return (
    <li className={styles.group}>
      <FacePicture
        className={styles.groupFace}
        url={group.cropUrl}
        who={t('faces.faceOn', { camera: cameraNames })}
        when={last}
      />
      <span className={styles.what}>
        <span className={styles.who}>{t('faces.seen', { count: group.count })}</span>
        <span className={styles.meta}>
          {first === last ? last : t('faces.seenSpan', { first, last })}
        </span>
        <span className={styles.meta}>{cameraNames}</span>
      </span>
      {canName && (
        <Button variant="link" className={styles.cardAction} onClick={onName}>
          {t('faces.nameGroup')}
        </Button>
      )}
    </li>
  );
}

/**
 * The Unknown faces tab (the faces feature at view; manage names): faces Bullseye saw but could
 * not name, grouped by likeness, each named once into a new person. Only faces from cameras whose
 * recordings the user may watch are in a group (Bullseye decides). When Bullseye's bounds cut the
 * groups short, a muted note says they are the newest unknown faces.
 */
export function UnknownFaces() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const names = useCameraNames(true);
  const [groups, setGroups] = useState<UnknownFaceGroup[] | null>(null);
  const [truncated, setTruncated] = useState(false);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [naming, setNaming] = useState<UnknownFaceGroup | null>(null);
  const [round, setRound] = useState(0);
  const changed = useCallback(() => {
    setRound((was) => was + 1);
  }, []);

  useEffect(() => {
    let alive = true;
    api.listUnknownFaceGroups().then(
      (found) => {
        if (!alive) return;
        setGroups(found.items);
        setTruncated(found.truncated);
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

  return (
    <>
      <div className={styles.head}>
        <InfoTip about={t('faces.unknownTab')}>{t('faces.unknownKept')}</InfoTip>
      </div>
      {failure !== null && (
        <LoadFailure
          quiet={groups !== null && groups.length > 0}
          error={failure.error}
          onRetry={() => {
            setFailure(null);
            changed();
          }}
        >
          <ErrorAlert>{describeError(failure.error).title}</ErrorAlert>
        </LoadFailure>
      )}
      {groups === null && failure === null && (
        <SkeletonGroup label={t('faces.unknownTab')}>
          <Skeleton shape="block" height={96} />
        </SkeletonGroup>
      )}
      {groups !== null &&
        (groups.length === 0 ? (
          <EmptyState icon={KIND_ICONS.face}>{t('faces.noUnknown')}</EmptyState>
        ) : (
          <ul className={styles.groups} aria-label={t('faces.unknownTab')}>
            {groups.map((group) => (
              <GroupTile
                key={group.id}
                group={group}
                cameraNames={group.cameras.map((camera) => names.get(camera) ?? camera).join(', ')}
                canName={canManage}
                onName={() => {
                  setNaming(group);
                }}
              />
            ))}
          </ul>
        ))}
      {groups !== null && truncated && <p className={styles.hint}>{t('faces.unknownNewest')}</p>}
      {naming !== null && (
        <NameGroupDialog
          group={naming}
          onNamed={() => {
            setNaming(null);
            changed();
          }}
          onClose={() => {
            setNaming(null);
          }}
        />
      )}
    </>
  );
}
