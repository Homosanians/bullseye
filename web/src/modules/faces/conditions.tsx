import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { FaceIdentitySummary } from '../../api/types';
import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import { EmptyState } from '../../components/EmptyState';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { Truncate } from '../../components/Truncate';
import { KIND_ICONS } from '../../events/EventGlyph';
import type { ConditionCardProps, ConditionSpec, ConditionWords } from '../conditions';
import { useFacesAccess } from './access';

/*
 * Face recognition's filter conditions in the filter editor (face conditions
 * everywhere), found by file (`modules/conditions.ts`) and offered only while faces
 * are on and the user views them. Person is `identity_match`, people by id (a renamed person stays
 * asked); Unknown face is `unknown_face`. Each reader of the filter finds faces only on cameras
 * whose recordings they may watch, and a notice names the person only to a recipient who may see
 * that face: Bullseye decides it per reader, so nothing here hides or narrows. Saved by the
 * editor's one Save.
 */

/** The people the user is shown, read once per card; none without the faces feature. */
function usePeople(): { people: readonly FaceIdentitySummary[]; loaded: boolean } {
  const api = useApi();
  const { canView } = useFacesAccess();
  const [people, setPeople] = useState<readonly FaceIdentitySummary[] | null>(null);
  useEffect(() => {
    if (!canView) return;
    let alive = true;
    api.listFaceIdentities().then(
      (found) => {
        if (alive) setPeople(found);
      },
      () => {
        if (alive) setPeople([]);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, canView]);
  return { people: people ?? [], loaded: people !== null };
}

function PersonCard({ condition, onChange, action, writable, error }: ConditionCardProps) {
  const { t } = useTranslation('core');
  const { people, loaded } = usePeople();
  const identities = condition.kind === 'identity_match' ? condition.identities : [];
  const items = useMemo<CheckboxTreeItem[]>(
    () =>
      people.map((person) => ({
        id: person.id,
        label: <Truncate>{person.name}</Truncate>,
        title: person.name,
        disabled: !writable,
      })),
    [people, writable],
  );
  if (condition.kind !== 'identity_match') return null;
  // People the filter holds whom I am not shown (or who are gone): kept as they are, never shown
  // by id, never dropped by a save.
  const shown = new Set(people.map((person) => person.id));
  const hidden = loaded ? identities.filter((id) => !shown.has(id)) : [];
  return (
    <SettingGroup title={t('faces.person')} info={t('faces.conditionPersonInfo')} action={action}>
      <SettingRow
        kind="block"
        label={t('faces.peopleTab')}
        labelFor="group"
        error={error?.message}
        note={hidden.length > 0 ? t('faces.conditionHidden', { count: hidden.length }) : undefined}
      >
        {() =>
          loaded && items.length === 0 ? (
            <EmptyState icon={KIND_ICONS.face} compact>
              {t('faces.conditionNoPeople')}
            </EmptyState>
          ) : (
            <CheckboxTree
              label={t('faces.peopleTab')}
              items={items}
              checked={new Set(identities.filter((id) => shown.has(id)))}
              onChange={(checked) => {
                onChange({ kind: 'identity_match', identities: [...hidden, ...checked] });
              }}
            />
          )
        }
      </SettingRow>
    </SettingGroup>
  );
}

function UnknownFaceCard({ condition, action }: ConditionCardProps) {
  const { t } = useTranslation('core');
  if (condition.kind !== 'unknown_face') return null;
  return (
    <SettingGroup
      title={t('faces.conditionUnknown')}
      info={t('faces.conditionUnknownInfo')}
      action={action}
    >
      <SettingNote>{t('faces.conditionUnknownNote')}</SettingNote>
    </SettingGroup>
  );
}

export const CONDITIONS: Readonly<Record<string, ConditionSpec>> = {
  identity_match: {
    Card: PersonCard,
    create: () => ({ kind: 'identity_match', identities: [] }),
  },
  unknown_face: {
    Card: UnknownFaceCard,
    create: () => ({ kind: 'unknown_face' }),
  },
};

/**
 * The words of the two kinds: the core's own (`filters/conditionWords.ts`), as the module has no
 * catalog of its own; they stand while faces are off too, and name no person.
 */
export function conditionWords(): Readonly<Record<string, ConditionWords>> {
  return {};
}
