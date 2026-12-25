import { Plus, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Button } from './Button';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './RankedList.module.css';
import { Select } from './Select';
import { SortableList } from './SortableList';

export interface RankedChoice {
  value: string;
  label: string;
  /**
   * Listed in the add row but cannot be picked: its label says why ("Mongolia, car (needs a Cyrillic
   * reader)"). One already in the list stays there, with its words, until removed.
   */
  disabled?: boolean;
}

export interface RankedListProps {
  /** The list's name: the add row is named after it ("Add to Video codecs"). */
  label: string;
  /** Ids of the texts that label the list (a setting row's label). */
  labelledBy?: string;
  /** Ids of the texts that describe the list: a row's note and error. */
  describedBy?: string;
  invalid?: boolean;
  disabled?: boolean;
  /** Every value that may be listed, in its usual order. */
  choices: readonly RankedChoice[];
  /** The values listed, most wanted first. */
  values: readonly string[];
  onChange: (values: string[]) => void;
  /** What the empty list means, in a few words ("Leaves the camera as it is"). */
  empty: string;
  /** The add row's words ("Add a codec"); "Add…" when absent. */
  add?: string;
}

/**
 * An ordered preference list, in one frame: the values listed, most wanted first, each with its
 * handle (`SortableList`: dragged, or lifted by Space and moved by the arrows), its place, its name
 * and a remove; then the add row, which opens the values not listed yet. Empty is a value of its
 * own, shown in `empty`'s words.
 */
export function RankedList({
  label,
  labelledBy,
  describedBy,
  invalid = false,
  disabled = false,
  choices,
  values,
  onChange,
  empty,
  add,
}: RankedListProps) {
  const { t } = useTranslation('core');
  const word = (value: string) => choices.find((choice) => choice.value === value)?.label ?? value;
  const left = choices.filter((choice) => !values.includes(choice.value));
  // A refused save focuses the first control marked refused: the add row, else the first remove.
  const refusedAt = invalid && left.length === 0 ? 0 : null;
  return (
    <div
      role="group"
      aria-label={labelledBy ? undefined : label}
      aria-labelledby={labelledBy}
      aria-describedby={describedBy}
      className={cx(styles.rankedList, invalid && styles.rankedListInvalid)}
      data-ranked-frame=""
    >
      {values.length === 0 ? (
        <span className={styles.rankedEmpty}>{empty}</span>
      ) : (
        <SortableList
          label={label}
          items={values}
          keyOf={(value) => value}
          nameOf={word}
          variant="ruled"
          disabled={disabled}
          onMove={onChange}
          render={(value, at) => (
            <div className={styles.rankedItem}>
              <span className={styles.rankedPlace} aria-hidden="true">
                {at + 1}
              </span>
              <span className={styles.rankedName}>{word(value)}</span>
              <Button
                variant="text"
                icon
                aria-label={t('rankedList.remove', { name: word(value) })}
                title={t('rankedList.removeTip')}
                aria-invalid={at === refusedAt || undefined}
                disabled={disabled}
                onClick={() => {
                  onChange(values.filter((one) => one !== value));
                }}
              >
                <Icon icon={X} size="sm" />
              </Button>
            </div>
          )}
        />
      )}
      {left.length > 0 && (
        <Select
          label={t('rankedList.addTo', { label })}
          hideLabel
          variant="quiet"
          leadingIcon={Plus}
          className={styles.rankedAdd}
          value=""
          placeholder={add ?? t('rankedList.add')}
          disabled={disabled}
          invalid={invalid}
          options={left}
          onChange={(event) => {
            onChange([...values, event.target.value]);
          }}
        />
      )}
    </div>
  );
}
