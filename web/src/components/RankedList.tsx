import { ChevronDown, ChevronUp, X } from 'lucide-react';
import { Button } from './Button';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './RankedList.module.css';
import { Select } from './Select';

export interface RankedChoice {
  value: string;
  label: string;
  /**
   * Listed in Add… but cannot be picked: its label says why ("Mongolia, car (needs a Cyrillic
   * reader)"). One already in the list stays there, with its words, until removed.
   */
  disabled?: boolean;
}

export interface RankedListProps {
  /** The list's name: the buttons and the add field are named after it ("Move H.264 up"). */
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
}

const ADD = '';

/**
 * An ordered preference list: the values listed, most wanted first, each with its
 * place, a move up, a move down and a remove; under them an add field holding the values not
 * listed yet. Empty is a value of its own, shown in `empty`'s words.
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
}: RankedListProps) {
  const word = (value: string) => choices.find((choice) => choice.value === value)?.label ?? value;
  const left = choices.filter((choice) => !values.includes(choice.value));
  const move = (from: number, to: number) => {
    const next = [...values];
    const [moved] = next.splice(from, 1);
    if (moved === undefined) return;
    next.splice(to, 0, moved);
    onChange(next);
  };
  return (
    <div
      role="group"
      aria-label={labelledBy ? undefined : label}
      aria-labelledby={labelledBy}
      aria-describedby={describedBy}
      className={cx(styles.rankedList, invalid && styles.rankedListInvalid)}
    >
      {values.length === 0 ? (
        <span className={styles.rankedEmpty}>{empty}</span>
      ) : (
        <ol className={styles.rankedItems}>
          {values.map((value, index) => (
            <li key={value} className={styles.rankedItem}>
              <span className={styles.rankedPlace} aria-hidden="true">
                {index + 1}
              </span>
              <span className={styles.rankedName}>{word(value)}</span>
              <Button
                variant="text"
                icon
                aria-label={`Move ${word(value)} up`}
                title="Move up"
                disabled={disabled || index === 0}
                onClick={() => {
                  move(index, index - 1);
                }}
              >
                <Icon icon={ChevronUp} size="sm" />
              </Button>
              <Button
                variant="text"
                icon
                aria-label={`Move ${word(value)} down`}
                title="Move down"
                disabled={disabled || index === values.length - 1}
                onClick={() => {
                  move(index, index + 1);
                }}
              >
                <Icon icon={ChevronDown} size="sm" />
              </Button>
              <Button
                variant="text"
                icon
                aria-label={`Remove ${word(value)}`}
                title="Remove"
                disabled={disabled}
                onClick={() => {
                  onChange(values.filter((one) => one !== value));
                }}
              >
                <Icon icon={X} size="sm" />
              </Button>
            </li>
          ))}
        </ol>
      )}
      {left.length > 0 && (
        <Select
          label={`Add to ${label}`}
          hideLabel
          className={styles.rankedAdd}
          value={ADD}
          disabled={disabled}
          invalid={invalid}
          options={[{ value: ADD, label: 'Add…', disabled: true }, ...left]}
          onChange={(event) => {
            if (event.target.value !== ADD) onChange([...values, event.target.value]);
          }}
        />
      )}
    </div>
  );
}
