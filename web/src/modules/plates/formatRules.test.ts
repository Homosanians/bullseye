import i18next from 'i18next';
import { expect, test } from 'vitest';
import { isSettings } from '../../api/shapes';
import { FIELDS } from './fields';
import {
  inScript,
  latinOf,
  maskShape,
  newId,
  ownFormatsOf,
  problemsOf,
  rankedAfterSave,
  readerLetters,
  unreadable,
  wireOf,
  type OwnFormat,
} from './formatRules';
import formats from './plate-formats.json';
import { formatWords, readText } from './readWords';

/*
 * Plate formats beyond Russia: the countries' choices, an admin's own formats
 * and their mask, and a read shown in its format's script. Every format and text here is invented.
 */

const english = { t: i18next.t.bind(i18next), language: 'en' };

const depot: OwnFormat = {
  id: 'own-depot',
  name: 'Depot',
  script: 'cyrillic',
  mask: 'L 99 LL',
  region: '9 9?',
  sets: [{ name: 'L', characters: 'а в е' }],
};

function choices(own: OwnFormat[] = []) {
  const spec = FIELDS['plates.formats'];
  if (spec?.control !== 'ranked') throw new Error('plates.formats is not a ranked list');
  return spec.choices({
    ...english,
    value: (path) => (path === 'plates.own_formats' ? own.map(wireOf) : null),
  });
}

test('a format the reader cannot read is listed but cannot be picked, and says why', () => {
  expect(choices()).toContainEqual({
    value: 'mn-car',
    label: 'Mongolia, car (needs a Cyrillic reader)',
    disabled: true,
  });
  expect(choices()).toContainEqual({
    value: 'jp-car',
    label: 'Japan, car (needs a kana reader)',
    disabled: true,
  });
  // A country with no one format names its part; one whose letters the reader leaves out says which.
  expect(choices()).toContainEqual({ value: 'us-tx-car', label: 'Texas, United States, car' });
  expect(choices()).toContainEqual({ value: 'de-car', label: 'Germany, car (Ä, Ö, Ü not read)' });
  // One whose longest forms are longer than the reader reads says so.
  expect(choices()).toContainEqual({
    value: 'in-car',
    label: 'India, car (longest forms not read)',
  });
  expect(
    choices()
      .filter((choice) => choice.disabled === true)
      .map((c) => c.value),
  ).toEqual(['mn-car', 'jp-car']);
});

test("an admin's own formats join the choices by name, one the reader cannot read disabled", () => {
  const yard: OwnFormat = {
    ...depot,
    id: 'own-yard',
    name: 'Yard',
    sets: [{ name: 'L', characters: 'жа' }],
  };

  const own = choices([depot, yard]).slice(formats.formats.length);

  expect(own).toEqual([
    { value: 'own-depot', label: 'Depot' },
    { value: 'own-yard', label: 'Yard (needs a Cyrillic reader)', disabled: true },
  ]);
  expect(unreadable(yard)).toBe('Ж');
});

test("letters typed in the plate's script are the reader's, and a read is shown back in its script", () => {
  expect(readerLetters('а в е ж', 'cyrillic')).toBe('ABEЖ');
  expect(readerLetters('αβη', 'greek')).toBe('ABH');
  expect(inScript('A123BE00', 'cyrillic')).toBe('А123ВЕ00');
  expect(inScript('ABE01', 'greek')).toBe('ΑΒΕ01');
  expect(inScript('A123BE00', 'latin')).toBe('A123BE00');
  // The read says its script; an older read takes its format's from the file; unknown stays as read.
  expect(readText({ text: 'X000XX00', format: 'ru-car' })).toBe('Х000ХХ00');
  expect(readText({ text: 'X12', format: 'own-depot', script: 'cyrillic' })).toBe('Х12');
  expect(readText({ text: 'X12', format: 'unknown' })).toBe('X12');
  // What the box stores and searches is Latin, whichever script it was typed in.
  expect(latinOf('а123ве00')).toBe('A123BE00');
  expect(latinOf('ΑΒΕ0')).toBe('ABE0');
});

test('a read of an own format without a country is said as Own format', () => {
  const regions = new Intl.DisplayNames(['en'], { type: 'region' });
  expect(formatWords({ format: 'own-depot', country: null }, english.t, regions)).toBe(
    'Own format',
  );
  expect(formatWords({ format: 'own-depot', country: 'DE' }, english.t, regions)).toBe('Germany');
});

test('a mask is a set letter, 9 a digit, ? after either optional, and separators never read', () => {
  expect(maskShape('L 99 LL', ['L'])).toEqual({ positions: 5, optional: 0 });
  expect(maskShape('L-9?.9/9', ['L'])).toEqual({ positions: 4, optional: 1 });
  expect(maskShape('?L', ['L'])).toEqual({ problem: 'question', character: '?' });
  expect(maskShape('V9', ['L'])).toEqual({ problem: 'noSet', character: 'V' });
  expect(maskShape('L_9', ['L'])).toEqual({ problem: 'character', character: '_' });
  expect(maskShape('9?', ['L'])).toEqual({ problem: 'nothing' });
  expect(maskShape('9'.repeat(25), ['L'])).toEqual({ problem: 'long' });
});

test('what is wrong with an own format is said at its field, as the box would refuse it', () => {
  expect(problemsOf(depot, [depot])).toEqual({});
  expect(problemsOf({ ...depot, id: 'own-2' }, [depot])).toEqual({ name: 'taken' });
  expect(problemsOf({ ...depot, name: ' ' }, [])).toEqual({ name: 'missing' });
  expect(problemsOf({ ...depot, country: 'de' }, [])).toEqual({ country: 'code' });
  expect(problemsOf({ ...depot, sets: [{ name: 'l', characters: 'A' }] }, [])).toMatchObject({
    set: { index: 0, problem: 'name' },
  });
  expect(problemsOf({ ...depot, mask: 'L999999999' }, [])).toEqual({
    mask: { problem: 'positions' },
  });
  expect(problemsOf({ ...depot, mask: 'L9?9?9?', region: '99?9?' }, [])).toEqual({
    mask: { problem: 'optional' },
  });
});

test('an own format keeps its shape through the wire, and a new one takes an own id', () => {
  expect(ownFormatsOf([wireOf(depot)])).toEqual([depot]);
  expect(ownFormatsOf([wireOf({ ...depot, region: '' })])[0]).not.toHaveProperty('region');
  expect(newId('Depot passes', [])).toBe('own-depot-passes');
  expect(newId('Depot', ['own-depot'])).toBe('own-depot-2');
  expect(newId('Двор', [])).toBe('own-format');
});

test('the settings answer with own formats, their sets nested, is one the app understands', () => {
  const answer = {
    revision: 1,
    values: [
      {
        path: 'plates.own_formats',
        value: [wireOf(depot)],
        source: 'global',
        unit: 'own plate formats',
        description: '',
      },
    ],
  };
  expect(isSettings(answer)).toBe(true);
});

test('a saved own format joins the ranked list when it is new or an edit made it readable, never past its limit', () => {
  const yard: OwnFormat = { ...depot, id: 'own-yard', sets: [{ name: 'L', characters: 'жа' }] };
  const fixed: OwnFormat = { ...yard, sets: [{ name: 'L', characters: 'ав' }] };

  expect(rankedAfterSave(['ru-car'], null, depot)).toEqual(['ru-car', 'own-depot']);
  expect(rankedAfterSave(['ru-car'], null, yard)).toBeNull();
  expect(rankedAfterSave(['ru-car'], yard, fixed)).toEqual(['ru-car', 'own-yard']);
  // An edit of a readable format the admin took off the list leaves it off.
  expect(rankedAfterSave(['ru-car'], depot, { ...depot, name: 'Depot 2' })).toBeNull();
  const full = Array.from({ length: 64 }, (_, i) => `zz-car${String(i)}`);
  expect(rankedAfterSave(full, null, depot)).toBeNull();
});
