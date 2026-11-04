import type { FeedView } from '../api/types';
import { Select } from '../components/Select';
import { FEED_CHOICES, type FeedChoice, viewChoice } from './feedChoice';
import styles from './feed.module.css';

export interface FeedPickerProps {
  choice: FeedChoice;
  onChoose: (choice: FeedChoice) => void;
  /** The user's views, listed after All events. */
  views: readonly FeedView[];
  /** On a phone the choices are chips in a row that scrolls sideways. */
  chips: boolean;
}

/**
 * What the feed shows: Alerts (the default), Detections, All events, then the
 * user's views. A select in a panel; chips on a phone, where a tap is one step.
 */
export function FeedPicker({ choice, onChoose, views, chips }: FeedPickerProps) {
  const options = [
    ...FEED_CHOICES,
    ...views.map((view) => ({ value: viewChoice(view.id), label: view.name })),
  ];
  if (chips) {
    return (
      <div className={styles.feedChips} role="group" aria-label="Show">
        {options.map((option) => (
          <button
            key={option.value}
            type="button"
            className={styles.feedChip}
            aria-pressed={option.value === choice}
            onClick={() => {
              onChoose(option.value);
            }}
          >
            {option.label}
          </button>
        ))}
      </div>
    );
  }
  return (
    <Select
      label="Show"
      hideLabel
      className={styles.feedSelect}
      options={options}
      value={options.some((option) => option.value === choice) ? choice : 'alerts'}
      onChange={(event) => {
        onChoose(event.target.value as FeedChoice);
      }}
    />
  );
}
