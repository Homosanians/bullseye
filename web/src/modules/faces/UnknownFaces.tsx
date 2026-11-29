import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { UnknownFaceGroup } from '../../api/types';
import { EmptyState } from '../../components/EmptyState';
import { InfoTip } from '../../components/InfoTip';
import { LoadFailure } from '../../components/LoadFailure';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { KIND_ICONS } from '../../events/EventGlyph';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { describeError } from '../../screens/errors';
import { useCameraNames } from '../../screens/settings/useCameraNames';
import { formatDateTime, formatDateWords } from '../../time/boxTime';
import { useFacesAccess } from './access';
import { FacePicture } from './parts';
import { WhoIsThisButton } from './WhoIsThis';
import styles from './faces.module.css';

/**
 * One group of unknown faces (design-system/components.md › Unknown face groups): its best face,
 * how many times it was seen, from when to when and on which cameras, the person it looks like,
 * and a manager's Who is this? (the one picker: someone enrolled, or a new person). A group is
 * never a person until named.
 */
function GroupTile({
  group,
  cameraNames,
  canName,
  onNamed,
}: {
  group: UnknownFaceGroup;
  cameraNames: string;
  canName: boolean;
  onNamed: () => void;
}) {
  const { t } = useTranslation('core');
  const first = formatDateWords(group.firstAt, { year: false });
  const last = formatDateWords(group.lastAt, { year: false });
  return (
    <li className={styles.group}>
      <FacePicture
        className={styles.groupFace}
        url={group.cropUrl}
        who={t('faces.faceOn', { camera: cameraNames })}
        when={formatDateTime(group.lastAt)}
      />
      <span className={styles.what}>
        <span className={styles.who}>{t('faces.seen', { count: group.count })}</span>
        <span className={styles.meta}>
          {first === last ? last : t('faces.seenSpan', { first, last })}
        </span>
        <span className={styles.meta}>{cameraNames}</span>
        {group.linkedPerson && (
          <span className={styles.meta}>
            {t('faces.groupLooksLike', { name: group.linkedPerson.name })}
          </span>
        )}
      </span>
      {canName && (
        <span className={styles.rowActions}>
          <WhoIsThisButton
            className={styles.cardAction}
            target={{ kind: 'group', id: group.id }}
            looksLike={group.linkedPerson ?? null}
            onDone={onNamed}
          />
        </span>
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
                onNamed={changed}
              />
            ))}
          </ul>
        ))}
      {groups !== null && truncated && <p className={styles.hint}>{t('faces.unknownNewest')}</p>}
    </>
  );
}
