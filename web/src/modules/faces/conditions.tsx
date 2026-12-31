import { useTranslation } from 'react-i18next';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import type { ConditionCardProps, ConditionSpec, ConditionWords } from '../conditions';

/*
 * Face recognition's own filter condition in the filter editor, found by file
 * (`modules/conditions.ts`) and offered only while faces are on and the user views them: Unknown
 * face, `unknown_face`. Its people are named by the core's card, By name. Each reader of the
 * filter finds faces only on cameras whose recordings they may watch: Bullseye decides it per
 * reader, so nothing here hides or narrows. Saved by the editor's one Save.
 */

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
  unknown_face: {
    Card: UnknownFaceCard,
    create: () => ({ kind: 'unknown_face' }),
  },
};

/**
 * The words of the kind: the core's own (`filters/conditionWords.ts`), as the module has no
 * catalog of its own; they stand while faces are off too, and name no one.
 */
export function conditionWords(): Readonly<Record<string, ConditionWords>> {
  return {};
}
