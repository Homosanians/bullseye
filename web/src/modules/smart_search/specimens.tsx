import { useState, type ReactNode } from 'react';
import { ActionLinks } from '../../components/ActionLinks';
import { Callout } from '../../components/Callout';
import { NumberField } from '../../components/NumberField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { TextInput } from '../../components/TextInput';
import { ToggleChip } from '../../components/ToggleChip';
import { DoDont } from '../../designSystem/DoDont';
import styles from './smart_search.module.css';

/*
 * Smart search's specimens on the design-system page (design-system/patterns/events.md › A module's
 * read folds into its track), found by file so the core names no module. Development-only words,
 * as the page's own are.
 */

/** A specimen block of the design-system page: its anchor, title, rule and drawing. */
export interface Specimen {
  id: string;
  title: string;
  rule: string;
  draw: () => ReactNode;
}

function Cards({ lines }: { lines: readonly string[] }) {
  return (
    <ul className={styles.cards}>
      {lines.map((line) => (
        <li key={line} className={styles.card}>
          {line}
        </li>
      ))}
    </ul>
  );
}

function FoldSpecimen() {
  return (
    <DoDont
      good={{
        example: <Cards lines={['Person, Gate, 12 s', 'Vehicle, Dune, 40 s']} />,
        why: "one card per track: what Smart search read is on the detection itself, and shows in the event's details.",
      }}
      bad={{
        example: (
          <Cards
            lines={['Person, Gate, 12 s', 'Smart search: seen, Gate', 'Vehicle, Dune, 40 s']}
          />
        ),
        why: 'a second event for the same person: it duplicates the detection and makes Search awkward.',
      }}
    />
  );
}

/** Good | Strong, as both of Smart search's condition cards draw it. */
function Strength() {
  const [value, setValue] = useState<'good' | 'strong'>('good');
  return (
    <SettingRow label="At least" labelFor="group">
      <SegmentedControl
        label="At least"
        options={[
          { value: 'good', label: 'Good' },
          { value: 'strong', label: 'Strong' },
        ]}
        value={value}
        onChange={setValue}
      />
    </SettingRow>
  );
}

function Chips({ words, pressed }: { words: readonly string[]; pressed: readonly string[] }) {
  return (
    <div className={styles.chips}>
      {words.map((word) => (
        <ToggleChip key={word} pressed={pressed.includes(word)} onPress={() => undefined}>
          {word}
        </ToggleChip>
      ))}
    </div>
  );
}

function AppearanceSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title="Appearance">
            <SettingRow kind="block" label="Values" labelFor="group">
              <Chips words={['Black', 'Red', 'Blue', 'Grey']} pressed={['Red', 'Blue']} />
            </SettingRow>
            <Strength />
          </SettingGroup>
        ),
        why: 'the values in words as toggle chips, any of them; how sure is Good or Strong.',
      }}
      bad={{
        example: (
          <SettingGroup title="Colour or way">
            <SettingRow kind="block" label="Values" labelFor="group">
              <Chips
                words={['upper_color:red', 'upper_color:blue', 'towards']}
                pressed={['upper_color:red']}
              />
            </SettingRow>
            <SettingRow label="Least confidence">
              {(ids) => (
                <NumberField
                  id={ids.controlId}
                  externalLabel
                  label="Least confidence"
                  unit="%"
                  value="80"
                  onChange={() => undefined}
                />
              )}
            </SettingRow>
          </SettingGroup>
        ),
        why: 'codes in the chips, and how sure as a percentage to type.',
      }}
    />
  );
}

function DescribesSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title="Described as">
            <SettingRow
              kind="block"
              label="Words"
              labelFor="group"
              error="This sentence has not been read: the AI worker is away. Try again once it is back."
            >
              {(ids) => (
                <TextInput
                  label="Words"
                  hideLabel
                  invalid={ids.invalid}
                  aria-describedby={ids.describedBy}
                  defaultValue="a person in a red jacket"
                />
              )}
            </SettingRow>
            <Strength />
          </SettingGroup>
        ),
        why: "Bullseye's refusal under the field it is about; how sure in words.",
      }}
      bad={{
        example: (
          <SettingGroup title="Described as">
            <SettingRow kind="block" label="Words" labelFor="group">
              <TextInput label="Words" hideLabel defaultValue="a person in a red jacket" />
            </SettingRow>
            <SettingRow label="Least cosine">
              {(ids) => (
                <NumberField
                  id={ids.controlId}
                  externalLabel
                  label="Least cosine"
                  value="0.137"
                  onChange={() => undefined}
                />
              )}
            </SettingRow>
            <p className={styles.card}>Saved</p>
          </SettingGroup>
        ),
        why: 'a cosine nobody can read, and a status line under the card where the Save button should carry the state.',
      }}
    />
  );
}

function RankedSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <Cards
            lines={[
              'Best matches first',
              'Gate 10:00:12, Person. Top colour: red, strong 0.91 (i)',
              'Yard 10:01:30. Matches your words, strong 0.30 (i)',
              'Dune, Scene. 07:01 to 09:30. Matches your words, good 0.25',
              'Gate 10:04:51, Vehicle. Matches your words, possible 0.12',
            ]}
          />
        ),
        why: 'one result per object, surest words first and by score within a word, its reason as a word and a score, the others behind the (i). A match under good says "possible".',
      }}
      bad={{
        example: (
          <Cards
            lines={[
              'Gate 10:00:12. 91%',
              'Yard 10:01:30. Exact match',
              'Dune. upper_color: red',
              'Gate 10:04:51. Matches your words, good 0.12',
            ]}
          />
        ),
        why: 'a percentage alone, "Exact match" (no score is exact), a reason in its code, and a weak match called good.',
      }}
    />
  );
}

function SimilarSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <Cards
            lines={[
              'Similar to Person, Gate, Nov 18, 10:00 AM (x)   [All kinds]',
              'Best matches first',
              'Gate 09:12:40, Person. Looks similar, strong 0.95',
              'Yard 08:30:05, Person. Looks similar, good 0.91',
            ]}
          />
        ),
        why: 'the event searched by is one removable chip, kept in the address; results keep its label until All kinds is pressed; each says how alike in a word and a score on the image scale.',
      }}
      bad={{
        example: (
          <Cards
            lines={[
              'Find similar (on an event with nothing to compare)',
              'Top colour: red, strong. Find similar (as if it were something read)',
              'Similar to Person: Dune, Vehicle. Looks similar, good 0.91',
              'Gate 10:00:00, Person. Looks similar, strong 1.00',
              'Gate 09:12:40, Person. 95% match',
              'Yard 08:30:05. Matches your words, strong 0.91',
            ]}
          />
        ),
        why: 'an action that can only fail, an action among the facts read, another kind of object unasked, the event itself as its own best match, a bare percentage, and the wording of a sentence on a picture comparison.',
      }}
    />
  );
}

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'one-event-per-track',
    title: 'One event per track',
    rule: "Smart search enriches the object's own detection event and never makes a second one, so the feed, the timeline and Search show one item for one track, with its reasons, and the event's details say what Smart search read, in its words.",
    draw: () => <FoldSpecimen />,
  },
  {
    id: 'appearance-condition',
    title: 'Smart search: Appearance',
    rule: "Filters (1g Task 14): an Appearance condition is its own card, contributed by Smart search. What is a Select of the attributes Bullseye can tell apart, in words; Values are the attribute's values as toggle chips, any of them; At least is Good or Strong, never a number. Its words come from the module's catalog.",
    draw: () => <AppearanceSpecimen />,
  },
  {
    id: 'describes-condition',
    title: 'Smart search: Described as',
    rule: "Filters (1g Task 14): a Described as condition is a sentence and how sure, Good or Strong. A sentence Bullseye cannot read is refused at the field, and the editor's one Save carries the mark: no status line.",
    draw: () => <DescribesSpecimen />,
  },
  {
    id: 'ranked-results',
    title: 'Ranked results and their reasons',
    rule: "Search (1g Task 13): while a sentence or a filter's attributes are asked, Smart search's results take the list's place: one result per object as its own event, a sentence's best first (\"Best matches first\", no day headings), each with its surest reason as a word and a score beside its press and the others behind an (i). A scene is a result whose kind word says Scene once, then its span; its player says Scene and the span, never a detector's tag. Attributes are matched through a saved filter's conditions, newest first, each still saying its attribute as a word and a score. Words lifted out of the sentence are removable chips; a sentence that could not be read is a warning Callout, and the other filters' results stay newest first, unranked, never a 0. The spans not searched are named under the list in words.",
    draw: () => <RankedSpecimen />,
  },
  {
    id: 'find-similar',
    title: 'Find similar',
    rule: "An event's details offer Find similar in their actions (a module's EVENT_ACTION slot, apart from what it read) while its object has a picture vector of the model in use, and never otherwise. It opens the ranked results by that object: one removable chip says what it was, its camera and when, and the address keeps it (similar=). Results keep the object's label; the All kinds chip beside it widens them (anyLabel=1). The object itself is never a result. Each result says Looks similar with a word and a score from the model's image bands, which are not a sentence's. An object that cannot be compared says why in a warning Callout; one that is gone or hidden says it is no longer available.",
    draw: () => <SimilarSpecimen />,
  },
  {
    id: 'text-model-missing',
    title: 'Its text model not installed',
    rule: '2026-11-27 (design-system/patterns/feedback.md › Error): on a fresh install no text model reads a sentence. Bullseye names it (textNotRead model_missing, with the family to install) and keeps "away" for an AI host it could not reach. The results show one warning Callout, "Smart search needs its text model, so these results match your other filters only.", with "Install it in the model library" as its action, which opens the Models tab at that family. The module\'s switch says the same under Needs models. Nothing downloads on its own.',
    draw: () => <MissingModelSpecimen />,
  },
];

function MissingModelSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <Callout
            tone="warning"
            action={
              <ActionLinks divided={false}>
                <a href="#text-model-missing">Install it in the model library</a>
              </ActionLinks>
            }
          >
            Smart search needs its text model, so these results match your other filters only.
          </Callout>
        ),
        why: 'what is missing, in words, and the one way to it: the model library at that family.',
      }}
      bad={{
        example: (
          <Callout tone="warning">
            Your description could not be read: the AI worker that reads it is away. These results
            match your other filters only.
          </Callout>
        ),
        why: '"worker away" while the worker answered and only a model is not installed: it blames something that is fine, will not go away by itself, and gives no way on.',
      }}
    />
  );
}
