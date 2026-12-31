import { useTranslation } from 'react-i18next';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { TextInput } from '../../components/TextInput';
import type { ConditionCardProps, ConditionSpec, ConditionWords } from '../conditions';
import { TEXT_MAX_LENGTH } from './plateText';

/*
 * The plates' own filter condition in the filter editor, found by file (`modules/conditions.ts`)
 * and offered only while plates are on and the user views them: a plate's text (`text_match`), as
 * Search asks it. Search also finds plates that hold the text; a saved filter never does, so the
 * card says its own rule. Its lists are "On a list", which every module with lists shares.
 */

function PlateTextCard({ condition, onChange, action, writable, error }: ConditionCardProps) {
  const { t } = useTranslation('core');
  if (condition.kind !== 'text_match') return null;
  return (
    <SettingGroup
      title={t('plates.conditionText')}
      info={t('plates.conditionTextInfo')}
      action={action}
    >
      {/* The field names itself (its own hidden label), so the row's label is not a second name. */}
      <SettingRow label={t('plates.plate')} labelFor="group" error={error?.message}>
        {(ids) => (
          <TextInput
            id={ids.controlId}
            label={t('plates.plate')}
            hideLabel
            placeholder={t('plates.searchHint')}
            maxLength={TEXT_MAX_LENGTH}
            disabled={!writable}
            invalid={ids.invalid}
            aria-describedby={ids.describedBy}
            value={condition.text}
            onChange={(event) => {
              onChange({ ...condition, text: event.target.value });
            }}
          />
        )}
      </SettingRow>
    </SettingGroup>
  );
}

export const CONDITIONS: Readonly<Record<string, ConditionSpec>> = {
  text_match: { Card: PlateTextCard, create: () => ({ kind: 'text_match', text: '' }) },
};

/** The kind's words are the core's own (`filters/conditionWords.ts`): the module has no catalog. */
export function conditionWords(): Readonly<Record<string, ConditionWords>> {
  return {};
}
