import { useState } from 'react';
import type { SettingData, SettingItem } from '../../api/types';
import { Checkbox } from '../../components/Checkbox';
import { ChipInput } from '../../components/ChipInput';
import { RadioGroup } from '../../components/Radio';
import { SettingRow } from '../../components/SettingRow';
import { CAMERA_GROUP, cameraPartWords, groupWords, sourceWords } from '../../events/eventWords';
import { caption, current, type Layer } from './fields';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

const PATH = 'events.counted';

/**
 * The four event sources, in the words of `eventWords` (never merged). The camera's
 * two are parts of its Camera group, told apart here because a setting counts them one by one.
 */
const cameraPart = (source: string) =>
  `${groupWords(CAMERA_GROUP)}: ${cameraPartWords(source).toLowerCase()}`;
const SOURCES = [
  { value: 'onvif_profile_t', label: cameraPart('onvif_profile_t') },
  { value: 'onvif_profile_m', label: cameraPart('onvif_profile_m') },
  { value: 'server_analytics', label: sourceWords('server_analytics') },
  { value: 'server_motion', label: sourceWords('server_motion') },
] as const;

type Mode = 'every' | 'only';

interface Picked {
  on: boolean;
  kinds: string[];
}

function read(value: SettingData | null): Record<string, Picked> {
  const picked: Record<string, Picked> = {};
  for (const source of SOURCES) picked[source.value] = { on: false, kinds: [] };
  if (!Array.isArray(value)) return picked;
  for (const item of value) {
    if (typeof item !== 'object') continue;
    const entry = picked[String(item.source)];
    if (!entry) continue;
    entry.on = true;
    if (typeof item.kind === 'string') entry.kinds.push(item.kind);
  }
  return picked;
}

function modesOf(picked: Record<string, Picked>): Record<string, Mode> {
  return Object.fromEntries(
    Object.entries(picked).map(([source, entry]) => [
      source,
      entry.kinds.length > 0 ? 'only' : 'every',
    ]),
  );
}

function write(picked: Record<string, Picked>, modes: Record<string, Mode>): SettingItem[] {
  return SOURCES.flatMap(({ value: source }) => {
    const entry = picked[source];
    if (!entry?.on) return [];
    return modes[source] === 'only' ? entry.kinds.map((kind) => ({ source, kind })) : [{ source }];
  });
}

/**
 * Which events protect footage and alert: a checkbox per source, and for a checked source the
 * radio pair "Every kind | Only these kinds", the second revealing a chip input of kinds.
 * The list replaces as a whole when saved.
 */
export function CountedEvents({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const stored = scope.stored(PATH);
  const [picked, setPicked] = useState(() => read(current(scope, PATH)));
  const [modes, setModes] = useState(() => modesOf(picked));
  // When the edit goes (saved, discarded) the boxes show what is stored again; after a reset,
  // what the setting returns to.
  const edit = scope.draft[PATH];
  const state = edit === undefined ? 'stored' : edit.inherit ? 'inherit' : 'edit';
  const [wasState, setWasState] = useState(state);
  if (wasState !== state) {
    setWasState(state);
    if (state !== 'edit') {
      const fresh = read(state === 'inherit' ? (edit?.wire ?? null) : (stored?.value ?? null));
      setPicked(fresh);
      setModes(modesOf(fresh));
    }
  }
  if (!stored) return null;

  function change(next: Record<string, Picked>, nextModes: Record<string, Mode>) {
    setPicked(next);
    // A source limited to kinds needs at least one kind before it can be saved.
    const complete = SOURCES.every(
      ({ value }) =>
        !next[value]?.on || nextModes[value] !== 'only' || next[value].kinds.length > 0,
    );
    scope.setDraft(PATH, { wire: write(next, nextModes), complete });
  }

  // A refusal names an entry of the list as written: "events.counted[1]" (its kind) or
  // "events.counted[1].source". Mark the source's chip input (or its checkbox) that wrote it.
  const written = write(picked, modes);
  const refusedAt = (source: string): 'checkbox' | 'kinds' | null => {
    for (const entry of scope.errorEntries) {
      const match = /^events\.counted\[(\d+)\](\.source)?/.exec(entry.path);
      if (!match) continue;
      const item = written[Number(match[1])];
      if (typeof item !== 'object' || item.source !== source) continue;
      return match[2] || modes[source] !== 'only' ? 'checkbox' : 'kinds';
    }
    return null;
  };
  const anyEntry = scope.errorEntries.some((entry) => /^events\.counted\[/.test(entry.path));

  const label = 'Events that count';
  return (
    <SettingRow
      label={label}
      labelFor="group"
      info="Counted events keep their footage for the event days and can alert. Plain motion still shows on the timeline when it does not count."
      path={PATH}
      error={scope.errors[PATH]}
      {...caption(scope, layer, PATH, label, (value) =>
        Array.isArray(value) ? `${value.length} source${value.length === 1 ? '' : 's'}` : '',
      )}
    >
      {(ids) => (
        <div
          role="group"
          aria-labelledby={ids.labelId}
          aria-describedby={ids.describedBy}
          className={styles.sources}
        >
          {SOURCES.map((source) => {
            const entry = picked[source.value] ?? { on: false, kinds: [] };
            const mode = modes[source.value] ?? 'every';
            return (
              <div key={source.value} className={styles.source}>
                <Checkbox
                  label={source.label}
                  checked={entry.on}
                  invalid={anyEntry ? refusedAt(source.value) === 'checkbox' : ids.invalid}
                  describedBy={refusedAt(source.value) === 'checkbox' ? ids.describedBy : undefined}
                  onChange={(event) => {
                    change(
                      { ...picked, [source.value]: { ...entry, on: event.target.checked } },
                      modes,
                    );
                  }}
                />
                {entry.on && (
                  <div className={styles.sourceDetail}>
                    <RadioGroup
                      label={`Kinds of ${source.label}`}
                      options={[
                        { value: 'every', label: 'Every kind' },
                        { value: 'only', label: 'Only these kinds' },
                      ]}
                      value={mode}
                      onChange={(next) => {
                        const nextModes = { ...modes, [source.value]: next };
                        setModes(nextModes);
                        change(picked, nextModes);
                      }}
                    />
                    {mode === 'only' && (
                      <ChipInput
                        label={`Kinds counted for ${source.label}`}
                        hideLabel
                        placeholder="Type a kind, such as person, and press Enter"
                        values={entry.kinds}
                        invalid={refusedAt(source.value) === 'kinds'}
                        describedBy={
                          refusedAt(source.value) === 'kinds' ? ids.describedBy : undefined
                        }
                        onChange={(kinds) => {
                          change({ ...picked, [source.value]: { ...entry, kinds } }, modes);
                        }}
                      />
                    )}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </SettingRow>
  );
}
