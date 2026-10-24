import { useState } from 'react';
import { Button } from '../../components/Button';
import { DatePicker } from '../../components/DatePicker';
import { Modal, ModalActions } from '../../components/Modal';
import { SegmentedControl } from '../../components/SegmentedControl';
import { TextInput } from '../../components/TextInput';
import { formatDateWords, formatClock } from '../../time/boxTime';
import { ZoneClock } from '../zoneClock';
import styles from './search.module.css';

const MINUTE_MS = 60_000;
const DAY_MS = 86_400_000;

interface Edge {
  day: string;
  /** `HH:MM` */
  time: string;
}

function edgeOf(clock: ZoneClock, ms: number): Edge {
  const p = clock.parts(ms);
  const two = (value: number) => String(value).padStart(2, '0');
  return { day: clock.dateValue(ms), time: `${two(p.hour)}:${two(p.minute)}` };
}

/** The instant of a day and a time of day in the zone; null when either is not a value. */
function instantOf(clock: ZoneClock, edge: Edge): number | null {
  const day = clock.dayOfDateValue(edge.day);
  const match = /^(\d{2}):(\d{2})$/.exec(edge.time);
  if (day === null || !match) return null;
  return day.fromMs + (Number(match[1]) * 60 + Number(match[2])) * MINUTE_MS;
}

export interface CustomRangeProps {
  zone: string;
  now: number;
  /** The range already chosen, to start from; otherwise the last 24 hours. */
  initial: { from: number; to: number } | null;
  onApply: (range: { from: number; to: number }) => void;
  onCancel: () => void;
}

/** "Custom…": a start and an end, each a day from a calendar and a time of day, in the box's zone. */
export function CustomRange({ zone, now, initial, onApply, onCancel }: CustomRangeProps) {
  const clock = new ZoneClock(zone);
  const [from, setFrom] = useState<Edge>(() => edgeOf(clock, initial?.from ?? now - DAY_MS));
  const [to, setTo] = useState<Edge>(() => edgeOf(clock, initial?.to ?? now));
  const [editing, setEditing] = useState<'from' | 'to'>('from');
  const [refused, setRefused] = useState<string | null>(null);
  const edge = editing === 'from' ? from : to;
  const setEdge = editing === 'from' ? setFrom : setTo;
  const words = (value: Edge) => {
    const ms = instantOf(clock, value);
    return ms === null
      ? 'not set'
      : `${formatDateWords(ms, { timeZone: zone, year: false })}, ${formatClock(ms, { timeZone: zone })}`;
  };

  return (
    <Modal title="Custom time" onClose={onCancel}>
      <div className={styles.custom}>
        <p className={styles.customSummary}>
          From {words(from)} to {words(to)}
        </p>
        <SegmentedControl
          label="Edit"
          fill
          options={[
            { value: 'from', label: 'From' },
            { value: 'to', label: 'To' },
          ]}
          value={editing}
          onChange={setEditing}
        />
        <DatePicker
          key={editing}
          value={edge.day}
          today={clock.dateValue(now)}
          onPick={(day) => {
            setRefused(null);
            setEdge({ ...edge, day });
          }}
        />
        <TextInput
          label={editing === 'from' ? 'Start time' : 'End time'}
          type="time"
          value={edge.time}
          onChange={(event) => {
            setRefused(null);
            setEdge({ ...edge, time: event.target.value });
          }}
        />
        {refused !== null && (
          <p role="alert" className={`${styles.message} ${styles.messageError}`}>
            {refused}
          </p>
        )}
      </div>
      <ModalActions>
        <Button block onClick={onCancel}>
          Cancel
        </Button>
        <Button
          variant="primary"
          block
          onClick={() => {
            const start = instantOf(clock, from);
            const end = instantOf(clock, to);
            if (start === null || end === null) {
              setRefused('Choose a day and a time for both ends.');
            } else if (end <= start) {
              setRefused('The end must be after the start.');
            } else {
              onApply({ from: start, to: end });
            }
          }}
        >
          Apply
        </Button>
      </ModalActions>
    </Modal>
  );
}
