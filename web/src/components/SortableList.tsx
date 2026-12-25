import { GripVertical } from 'lucide-react';
import { useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './SortableList.module.css';

export interface SortableListProps<Item> {
  /** Names the list for assistive technology ("My filters"). */
  label: string;
  items: readonly Item[];
  keyOf: (item: Item) => string;
  /** An item's name, for its handle and the announcements ("Front door"). */
  nameOf: (item: Item) => string;
  /** The row's own content, beside its handle; `at` is its place as shown, which a drag changes. */
  render: (item: Item, at: number) => ReactNode;
  /** The new order, once an item is dropped. */
  onMove: (keys: string[]) => void;
  /** Whether an order may be dropped (pinned first, say); refused, the row shows it and goes back. */
  canDrop?: (key: string, order: readonly string[]) => boolean;
  /** Said when a drop is refused ("Pinned filters stay first"). */
  refusal?: string;
  /** `ruled`: a hairline between the rows and the grips always drawn, for a list in a frame. */
  variant?: 'plain' | 'ruled';
  /** Nothing can be moved. */
  disabled?: boolean;
}

const move = <T,>(list: readonly T[], from: number, to: number): T[] => {
  const next = [...list];
  const [taken] = next.splice(from, 1);
  if (taken !== undefined) next.splice(to, 0, taken);
  return next;
};

/**
 * A list put in order by dragging each row by its grip (of
 * Move up and Move down in a menu). Pointer and touch drag the grip; from the keyboard, focus the
 * grip, Space lifts the row, the arrows move it, Space (or leaving it) drops it and Escape puts it
 * back. Each step is said aloud. No library: the rows are few and one axis, and pointer events cover mouse and touch.
 */
export function SortableList<Item>({
  label,
  items,
  keyOf,
  nameOf,
  render,
  onMove,
  canDrop = () => true,
  refusal = 'It cannot go there',
  variant = 'plain',
  disabled = false,
}: SortableListProps<Item>) {
  const keys = items.map(keyOf);
  const [order, setOrder] = useState<string[] | null>(null);
  const [lifted, setLifted] = useState<string | null>(null);
  const [said, setSaid] = useState('');
  // The list changed under a lifted row (read again): the drag is cancelled, never sent half-known.
  const [heldKeys, setHeldKeys] = useState(keys.join('\n'));
  if (heldKeys !== keys.join('\n')) {
    setHeldKeys(keys.join('\n'));
    if (lifted !== null) {
      setLifted(null);
      setOrder(null);
      setSaid('The list changed; the row was put back.');
    }
  }
  const rows = useRef(new Map<string, HTMLLIElement>());
  const frame = useRef<HTMLUListElement>(null);
  const dragging = useRef<{ key: string; pointerId: number } | null>(null);
  const shown = order ?? keys;
  const byKey = new Map(items.map((item) => [keyOf(item), item]));
  const name = (key: string) => {
    const item = byKey.get(key);
    return item === undefined ? key : nameOf(item);
  };
  const place = (key: string, list: readonly string[]) =>
    `${name(key)}, ${String(list.indexOf(key) + 1)} of ${String(list.length)}`;

  const refused = lifted !== null && order !== null && !canDrop(lifted, order);
  const drop = (key: string, list: string[]) => {
    setLifted(null);
    setOrder(null);
    if (!canDrop(key, list)) {
      setSaid(`${refusal}. ${name(key)} put back, ${place(key, keys)}.`);
      return;
    }
    setSaid(`${place(key, list)}. Dropped.`);
    if (list.join('\n') !== keys.join('\n')) onMove(list);
  };

  const onKey = (key: string) => (event: KeyboardEvent<HTMLButtonElement>) => {
    const list = order ?? keys;
    const at = list.indexOf(key);
    if (event.key === ' ' || event.key === 'Enter') {
      event.preventDefault();
      if (lifted === key) drop(key, list);
      else {
        setLifted(key);
        setOrder([...keys]);
        setSaid(
          `${place(key, keys)}. Lifted: the arrows move it, Space drops it, Escape puts it back.`,
        );
      }
      return;
    }
    if (lifted !== key) return;
    if (event.key === 'Escape') {
      // It goes no further: not to the panel or dialog around the list, which it would close.
      event.preventDefault();
      event.stopPropagation();
      setLifted(null);
      setOrder(null);
      setSaid(`${name(key)} put back, ${place(key, keys)}.`);
      return;
    }
    const step = event.key === 'ArrowUp' ? -1 : event.key === 'ArrowDown' ? 1 : 0;
    if (step === 0) return;
    event.preventDefault();
    const to = Math.min(list.length - 1, Math.max(0, at + step));
    const next = move(list, at, to);
    setOrder(next);
    setSaid(canDrop(key, next) ? place(key, next) : `${place(key, next)}. ${refusal}.`);
  };

  const onDown = (key: string) => (event: PointerEvent<HTMLButtonElement>) => {
    if (event.button !== 0) return;
    // The list holds the pointer, not the grip: the dragged row moves in the page, and an element that
    // is moved loses the pointer.
    frame.current?.setPointerCapture(event.pointerId);
    dragging.current = { key, pointerId: event.pointerId };
    setLifted(key);
    setOrder([...keys]);
  };
  /** The drag of this pointer; null once it was put back (Escape, the list changed). */
  const heldBy = (event: PointerEvent) => {
    const held = dragging.current;
    return held?.pointerId === event.pointerId && held.key === lifted ? held : null;
  };
  const onPointerMove = (event: PointerEvent<HTMLUListElement>) => {
    const held = heldBy(event);
    if (held === null) return;
    const list = order ?? keys;
    // The row under the pointer, by the rows' middles: the lifted one takes its place.
    let to = list.length - 1;
    for (const [at, key] of list.entries()) {
      const box = rows.current.get(key)?.getBoundingClientRect();
      if (box && event.clientY < box.top + box.height / 2) {
        to = at;
        break;
      }
    }
    const from = list.indexOf(held.key);
    if (to !== from) setOrder(move(list, from, to));
  };
  const onUp = (event: PointerEvent<HTMLUListElement>) => {
    const held = heldBy(event);
    if (dragging.current?.pointerId === event.pointerId) dragging.current = null;
    if (held !== null) drop(held.key, order ?? keys);
  };
  // Left while lifted from the keyboard (Tab, a click elsewhere): it stays where it is shown.
  const onBlur = (key: string) => () => {
    if (lifted === key && dragging.current === null) drop(key, order ?? keys);
  };

  return (
    <>
      <ul
        ref={frame}
        className={cx(styles.sortable, variant === 'ruled' && styles.ruled)}
        aria-label={label}
        onPointerMove={onPointerMove}
        onPointerUp={onUp}
        onPointerCancel={onUp}
      >
        {shown.map((key, at) => {
          const item = byKey.get(key);
          if (item === undefined) return null;
          return (
            <li
              key={key}
              ref={(element) => {
                if (element) rows.current.set(key, element);
                else rows.current.delete(key);
              }}
              className={styles.sortableRow}
              data-lifted={lifted === key || undefined}
              data-refused={(lifted === key && refused) || undefined}
            >
              <button
                type="button"
                className={styles.sortableGrip}
                aria-label={`Move ${nameOf(item)}`}
                aria-pressed={lifted === key}
                title="Drag to put in order"
                disabled={disabled || shown.length < 2}
                onKeyDown={onKey(key)}
                onBlur={onBlur(key)}
                onPointerDown={onDown(key)}
              >
                <Icon icon={GripVertical} size="sm" />
              </button>
              <div className={styles.sortableBody}>{render(item, at)}</div>
            </li>
          );
        })}
      </ul>
      <span className={styles.sortableSaid} role="status" aria-live="assertive">
        {said}
      </span>
    </>
  );
}
