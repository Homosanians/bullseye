import { useCallback, useMemo, useRef, useState } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { useEditCount } from '../../components/useEditCount';
import { ZONES_MAX, type Zone } from '../../api/types';
import { describeError, type ErrorMessage } from '../errors';
import { centredRectangle } from './polygon';
import { forgetPrivacyMasks } from '../../video/privacyMasks';

/*
 * A camera's zones while they are edited: the list as kept and the list as edited, each zone with
 * a key of its own (a new zone has no id until it is saved). The camera's panel holds it, so the
 * edits survive a change of tab and the panel can ask before it closes over them.
 */

/** A zone as edited: the wire's zone with a key that stays while it is edited. */
export interface EditZone extends Zone {
  key: string;
}

/** The colours a new zone takes in turn: the chart series, never a status colour. */
export const ZONE_COLOURS = ['series-1', 'series-2', 'series-3', 'series-4', 'series-5'] as const;

/** The design-system colour of a zone, as a CSS value; a name that is not a token's falls back to the first. */
export function zoneColour(name: string): string {
  return /^[a-z0-9-]+$/.test(name) ? `var(--color-${name})` : `var(--color-${ZONE_COLOURS[0]})`;
}

/**
 * A zone as the server takes it: labels only for an object mask, no size for a privacy mask (it
 * hides no detection), and never `usedBy` (the filters that refer to it are the server's to say; a
 * save touches none).
 */
export function toWire(zone: EditZone): Zone {
  return {
    id: zone.id,
    name: zone.name,
    kind: zone.kind,
    points: zone.points.map((point) => ({ x: point.x, y: point.y })),
    labels: zone.kind === 'object_mask' ? [...zone.labels] : [],
    minBoxHeight: zone.kind === 'privacy_mask' ? null : zone.minBoxHeight,
    color: zone.color,
  };
}

/**
 * The filters a save would leave matching nothing through their zone: those that use a saved zone
 * which the edited list removes or makes a mask (by id; a filter counted once). Saving still goes
 * ahead once confirmed: a save never changes a filter.
 */
export function filtersLeftWithoutZone(
  saved: readonly EditZone[],
  zones: readonly EditZone[],
): string[] {
  const left = new Set<string>();
  for (const zone of saved) {
    if (zone.kind !== 'zone' || zone.id === '') continue;
    const now = zones.find((one) => one.id === zone.id);
    if (now !== undefined && now.kind === 'zone') continue;
    for (const user of zone.usedBy ?? []) left.add(user.id);
  }
  return [...left];
}

const sameList = (a: readonly EditZone[], b: readonly EditZone[]) =>
  JSON.stringify(a.map(toWire)) === JSON.stringify(b.map(toWire));

/** A field error of a zone, keyed `<zone key>.<field>`; the list's own under `zones`. */
export type ZoneErrors = Readonly<Record<string, string>>;

const FIELD_PATH = /^zones\[(\d+)\](?:\.(\w+))?/;

export interface ZoneDraft {
  status: 'idle' | 'loading' | 'ready' | 'failed';
  /** Why the zones could not be read. */
  failure: ErrorMessage | null;
  saved: readonly EditZone[];
  zones: readonly EditZone[];
  /** Counts up on Cancel and Save, so a form drops the text it held. */
  version: number;
  selected: string | null;
  select: (key: string | null) => void;
  /** Reads the zones the first time it is called; later calls do nothing. */
  load: () => void;
  set: <Field extends keyof Zone>(key: string, field: Field, value: Zone[Field]) => void;
  add: () => void;
  remove: (key: string) => void;
  /** True while the list differs from the one kept. */
  changed: boolean;
  /** True when another zone can be added. */
  canAdd: boolean;
  pending: boolean;
  errors: ZoneErrors;
  /** A failed save that no field explains. */
  saveFailure: ErrorMessage | null;
  /** True when the list was kept. */
  save: () => Promise<boolean>;
  cancel: () => void;
}

/** The name a new zone gets: "Zone 3", the first such name not taken. */
function freshName(zones: readonly EditZone[]): string {
  const taken = new Set(zones.map((zone) => zone.name.trim().toLowerCase()));
  for (let n = zones.length + 1; ; n += 1) {
    const name = `Zone ${String(n)}`;
    if (!taken.has(name.toLowerCase())) return name;
  }
}

function freshColour(zones: readonly EditZone[]): string {
  const used = new Set(zones.map((zone) => zone.color));
  return (
    ZONE_COLOURS.find((colour) => !used.has(colour)) ?? ZONE_COLOURS[zones.length % 5] ?? 'series-1'
  );
}

export function useZoneDraft(deviceId: string): ZoneDraft {
  const api = useApi();
  const [status, setStatus] = useState<ZoneDraft['status']>('idle');
  const [failure, setFailure] = useState<ErrorMessage | null>(null);
  const [saved, setSaved] = useState<readonly EditZone[]>([]);
  const [zones, setZones] = useState<readonly EditZone[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [version, setVersion] = useState(0);
  const [pending, setPending] = useState(false);
  const [errors, setErrors] = useState<ZoneErrors>({});
  const [saveFailure, setSaveFailure] = useState<ErrorMessage | null>(null);
  const asked = useRef(false);
  const nextKey = useRef(1);
  const edits = useEditCount();

  const keep = useCallback((list: readonly Zone[]) => {
    const kept = list.map((zone) => ({ ...zone, key: zone.id }));
    setSaved(kept);
    setZones(kept);
    return kept;
  }, []);

  const load = useCallback(() => {
    if (asked.current) return;
    asked.current = true;
    setStatus('loading');
    api.getZones(deviceId).then(
      (list) => {
        const kept = keep(list);
        setSelected(kept[0]?.key ?? null);
        setStatus('ready');
      },
      (error: unknown) => {
        setFailure(describeError(error));
        setStatus('failed');
      },
    );
  }, [api, deviceId, keep]);

  const set = useCallback(
    <Field extends keyof Zone>(key: string, field: Field, value: Zone[Field]) => {
      edits.add();
      setZones((was) => was.map((zone) => (zone.key === key ? { ...zone, [field]: value } : zone)));
      setErrors((was) => {
        const name = `${key}.${field}`;
        if (!(name in was)) return was;
        return Object.fromEntries(Object.entries(was).filter(([path]) => path !== name));
      });
    },
    [edits],
  );

  const add = useCallback(() => {
    const key = `new-${String(nextKey.current++)}`;
    edits.add();
    setZones((was) =>
      was.length >= ZONES_MAX
        ? was
        : [
            ...was,
            {
              key,
              id: '',
              name: freshName(was),
              kind: 'zone',
              points: centredRectangle(),
              labels: [],
              minBoxHeight: null,
              color: freshColour(was),
            },
          ],
    );
    setSelected(key);
  }, [edits]);

  const remove = useCallback(
    (key: string) => {
      const at = zones.findIndex((zone) => zone.key === key);
      const rest = zones.filter((zone) => zone.key !== key);
      edits.add();
      setZones(rest);
      setSelected(rest[Math.min(at, rest.length - 1)]?.key ?? null);
    },
    [zones, edits],
  );

  const cancel = useCallback(() => {
    setZones(saved);
    setErrors({});
    setSaveFailure(null);
    setVersion((was) => was + 1);
    setSelected((was) => (saved.some((zone) => zone.key === was) ? was : (saved[0]?.key ?? null)));
  }, [saved]);

  const save = useCallback(async () => {
    const sent = zones;
    const before = edits.now();
    setPending(true);
    setSaveFailure(null);
    try {
      const kept = await api.putZones(deviceId, sent.map(toWire));
      // A privacy mask drawn or moved: every player reads the masks again.
      forgetPrivacyMasks(api);
      // The answer keeps the order sent: each zone keeps its key, a new one now with its id.
      const stored = kept.map((zone, at) => ({
        ...zone,
        key: sent[at]?.key ?? `new-${String(nextKey.current++)}`,
      }));
      setSaved(stored);
      // What was drawn or changed meanwhile stays; a zone that was new is known by its id from now on.
      setZones((now) =>
        now === sent
          ? stored
          : now.map((zone) =>
              zone.id === ''
                ? { ...zone, id: stored.find(({ key }) => key === zone.key)?.id ?? '' }
                : zone,
            ),
      );
      setErrors({});
      // Drawn afresh, unless the person is in the middle of a change.
      if (edits.now() === before) setVersion((was) => was + 1);
      return true;
    } catch (error) {
      const fields = error instanceof ApiError ? (error.problem.errors ?? []) : [];
      const next: Record<string, string> = {};
      let first: string | null = null;
      let unplaced = false;
      for (const field of fields) {
        const match = FIELD_PATH.exec(field.path);
        const zone = match ? sent[Number(match[1])] : undefined;
        if (zone) {
          next[`${zone.key}.${match?.[2] ?? 'points'}`] = field.message;
          first ??= zone.key;
        } else if (field.path === 'zones') {
          next.zones = field.message;
        } else {
          unplaced = true;
        }
      }
      setErrors(next);
      if (first !== null) setSelected(first);
      if (fields.length === 0 || unplaced) setSaveFailure(describeError(error));
      return false;
    } finally {
      setPending(false);
    }
  }, [api, deviceId, zones, edits]);

  const changed = useMemo(() => !sameList(zones, saved), [zones, saved]);

  return {
    status,
    failure,
    saved,
    zones,
    version,
    selected,
    select: setSelected,
    load,
    set,
    add,
    remove,
    changed,
    canAdd: zones.length < ZONES_MAX,
    pending,
    errors,
    saveFailure,
    save,
    cancel,
  };
}
