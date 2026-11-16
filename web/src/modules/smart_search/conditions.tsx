import type { i18n } from 'i18next';
import { useTranslation } from 'react-i18next';
import {
  SMART_SEARCH_TEXT_MAX,
  type FilterCondition,
  type SmartSearchVocabularyEntry,
  type SmartSearchWord,
} from '../../api/types';
import { Button } from '../../components/Button';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { TextInput } from '../../components/TextInput';
import { ToggleChip } from '../../components/ToggleChip';
import type { ConditionCardProps, ConditionSpec, ConditionWords } from '../conditions';
import { useVocabulary } from './vocabulary';
import {
  STRONG_CONFIDENCE,
  attributeName,
  capital,
  valueName,
  wordsOf,
  type SmartSearchT,
} from './words';
import styles from './smart_search.module.css';

/*
 * Smart search's two filter conditions in the filter editor (1g D14, Task 14), found by file
 * (`modules/conditions.ts`): each its own card in What, offered by "Add condition" while the module
 * is on. How sure is a word, Good or Strong, never a number (D13). Saved by the editor's one Save.
 */

type Attribute = Extract<FilterCondition, { kind: 'attribute' }>;
type Describes = Extract<FilterCondition, { kind: 'describes' }>;

/** The attribute a new Appearance starts on: the first the box reads on a person. */
const FIRST_ATTRIBUTE = 'upper_color';

/** Good or Strong, side by side: how sure Smart search must be. */
function StrengthRow({
  t,
  value,
  writable,
  onChange,
}: {
  t: SmartSearchT;
  value: SmartSearchWord;
  writable: boolean;
  onChange: (next: SmartSearchWord) => void;
}) {
  return (
    <SettingRow label={t('conditions.atLeast')} labelFor="group" info={t('conditions.atLeastInfo')}>
      <SegmentedControl
        label={t('conditions.atLeast')}
        options={[
          { value: 'good', label: t('conditions.good'), disabled: !writable },
          { value: 'strong', label: t('conditions.strong'), disabled: !writable },
        ]}
        value={value}
        onChange={onChange}
      />
    </SettingRow>
  );
}

function AppearanceCard({ condition, onChange, action, writable, error }: ConditionCardProps) {
  const { t, i18n } = useTranslation('smart_search');
  const vocabulary = useVocabulary();
  if (condition.kind !== 'attribute') return null;
  const entries: readonly SmartSearchVocabularyEntry[] = vocabulary.items ?? [];
  const entry = entries.find((one) => one.attribute === condition.attribute);
  // Until the vocabulary is read (or for an attribute it no longer has) the values held are shown.
  const values = entry?.values ?? condition.values.map((value) => ({ value, word: value }));
  const known = new Set(entries.map((one) => one.attribute));
  const options = [
    ...entries.map((one) => ({
      value: one.attribute,
      label: attributeName(t, one.attribute) ?? one.word,
    })),
    ...(known.has(condition.attribute)
      ? []
      : [
          {
            value: condition.attribute,
            label: attributeName(t, condition.attribute) ?? t('conditions.appearance'),
          },
        ]),
  ];
  const put = (next: Partial<Attribute>) => {
    onChange({ ...condition, ...next });
  };
  const toggle = (value: string) => {
    put({
      values: condition.values.includes(value)
        ? condition.values.filter((one) => one !== value)
        : [...condition.values, value],
    });
  };
  return (
    <SettingGroup
      title={t('conditions.appearance')}
      info={t('conditions.appearanceInfo')}
      action={action}
    >
      <SettingRow label={t('conditions.attribute')}>
        {(ids) => (
          <Select
            id={ids.controlId}
            label={t('conditions.attribute')}
            hideLabel
            options={options}
            disabled={!writable}
            value={condition.attribute}
            onChange={(event) => {
              // Another attribute's values are its own: the picks start again.
              put({ attribute: event.target.value, values: [] });
            }}
          />
        )}
      </SettingRow>
      <SettingRow
        label={t('conditions.values')}
        labelFor="group"
        wide
        error={error}
        note={condition.values.length === 0 ? t('conditions.anyValue') : undefined}
      >
        {(ids) => (
          <div
            className={styles.chips}
            role="group"
            aria-labelledby={ids.labelId}
            aria-describedby={ids.describedBy}
          >
            {values.map((one) => (
              <ToggleChip
                key={one.value}
                pressed={condition.values.includes(one.value)}
                onPress={() => {
                  if (writable) toggle(one.value);
                }}
              >
                {capital(valueName(t, condition.attribute, one.value) ?? one.word, i18n.language)}
              </ToggleChip>
            ))}
          </div>
        )}
      </SettingRow>
      <StrengthRow
        t={t}
        writable={writable}
        value={(condition.minConfidence ?? 0) >= STRONG_CONFIDENCE ? 'strong' : 'good'}
        onChange={(word) => {
          const next: Attribute = { ...condition };
          // Good is the module's own minimum: the condition then asks nothing more.
          if (word === 'strong') next.minConfidence = STRONG_CONFIDENCE;
          else delete next.minConfidence;
          onChange(next);
        }}
      />
      {vocabulary.failed && (
        <SettingNote>
          {t('conditions.vocabularyFailed')}{' '}
          <Button variant="link" onClick={vocabulary.retry}>
            {t('conditions.tryAgain')}
          </Button>
        </SettingNote>
      )}
    </SettingGroup>
  );
}

function DescribesCard({ condition, onChange, action, writable, error }: ConditionCardProps) {
  const { t } = useTranslation('smart_search');
  if (condition.kind !== 'describes') return null;
  const put = (next: Partial<Describes>) => {
    onChange({ ...condition, ...next });
  };
  return (
    <SettingGroup
      title={t('conditions.describes')}
      info={t('conditions.describesInfo')}
      action={action}
    >
      {/* The field names itself (its own hidden label), so the row's label is not a second name. */}
      <SettingRow label={t('conditions.sentence')} labelFor="group" wide error={error}>
        {(ids) => (
          <TextInput
            id={ids.controlId}
            label={t('conditions.sentence')}
            hideLabel
            className={styles.sentence}
            placeholder={t('conditions.sentenceHint')}
            maxLength={SMART_SEARCH_TEXT_MAX}
            disabled={!writable}
            invalid={ids.invalid}
            aria-describedby={ids.describedBy}
            value={condition.text}
            onChange={(event) => {
              put({ text: event.target.value });
            }}
          />
        )}
      </SettingRow>
      <StrengthRow
        t={t}
        writable={writable}
        value={condition.strength}
        onChange={(strength) => {
          put({ strength });
        }}
      />
    </SettingGroup>
  );
}

export const CONDITIONS: Readonly<Record<string, ConditionSpec>> = {
  attribute: {
    Card: AppearanceCard,
    create: () => ({ kind: 'attribute', attribute: FIRST_ATTRIBUTE, values: [] }),
  },
  describes: {
    Card: DescribesCard,
    create: () => ({ kind: 'describes', text: '', strength: 'good' }),
  },
};

/** The words of the two kinds, in the page's language (`modules/conditions.ts`). */
export function conditionWords(instance: i18n): Readonly<Record<string, ConditionWords>> {
  return wordsOf(instance.getFixedT(null, 'smart_search'), instance.language);
}
