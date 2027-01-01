import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18next from 'i18next';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane, type MockOptions } from '../../api/mock';
import { PERMISSIONS, type Me } from '../../api/types';
import { leadInOf, playFromMs } from '../../events/playFrom';
import { filterHref } from '../../screens/events/eventsAddress';
import { liveHref } from '../../screens/liveAddress';
import { AREAS } from '../../screens/areas';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { chooseOption } from '../../test/chooseOption';
import { stubViewportWidth } from '../../test/viewport';
import { FIELDS } from './fields';
import formats from './plate-formats.json';
import { Plates } from './Plates';

/*
 * The Plates screen, at 375 px (a phone), against the mock box, whose
 * plates are made up. Reads open their moment in playback; an administrator adds a read to a list,
 * keeps lists (each born with its filter) and known vehicles; anyone else only looks.
 */

const NOW = Date.now();

beforeEach(() => {
  stubViewportWidth(375);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

const area = AREAS.find((one) => one.id === 'plates');
if (!area) throw new Error('The Plates area is missing');

/** The mock box with every request noted. */
async function box(options: MockOptions = {}, refuse?: (request: string) => boolean) {
  const mock = createMockControlPlane(NOW, options);
  const requests: string[] = [];
  const fetch: Fetch = (input, init) => {
    const request = `${init?.method ?? 'GET'} ${input}`;
    requests.push(request);
    if (refuse?.(request)) {
      return Promise.resolve(
        Response.json(
          { type: 'about:blank', title: 'Bullseye is busy', status: 503 },
          { status: 503, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      );
    }
    return mock.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  if (options.as === undefined) await api.updateSettings({ values: { 'analysis.plates': true } });
  return { api, requests };
}

const VIEWER: Me = {
  id: 'viewer',
  name: 'Viewer',
  email: null,
  level: 'viewOnly',
  permissions: PERMISSIONS.filter((one) => one === 'live' || one === 'playback'),
  isAdmin: false,
  mustChangePassword: false,
};

function renderPlates(api: ApiClient, path = '', me: Me = ADMIN_ME) {
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin me={me}>{area && <Plates area={area} path={path} />}</AsAdmin>
    </ApiContext>,
  );
  return user;
}

const readsList = () => screen.findByRole('list', { name: 'Recent reads' });
const rowOf = async (text: string) =>
  (await within(await readsList()).findByText(text)).closest('li') as HTMLElement;

test('a read row opens playback at its moment', async () => {
  const { api } = await box();
  renderPlates(api);
  const [read] = (await api.listPlateReads({ text: 'ZZ1001' })).items;
  if (!read) throw new Error('the mock has no ZZ1001');

  const row = await rowOf('ZZ1001');
  const open = within(row).getByRole('link', { name: /ZZ1001/ });

  expect(open).toHaveAttribute(
    'href',
    liveHref(read.camera, playFromMs(Date.parse(read.at), leadInOf(ADMIN_ME))),
  );
  // The row says the camera and the list it is on.
  expect(within(row).getByText(/^Gate, /)).toBeInTheDocument();
  expect(within(row).getByText('Staff')).toBeInTheDocument();
});

test('a read below the confidence setting is marked, a sure one says so in words', async () => {
  const { api } = await box();
  renderPlates(api);
  expect(within(await rowOf('XQ5507')).getByText('Unsure')).toBeInTheDocument();
  expect(within(await rowOf('ZZ1001')).getByText('Sure')).toBeInTheDocument();
  expect(within(await rowOf('ZZ1001')).queryByText('Unsure')).toBeNull();
  // Words only: no percentage anywhere.
  expect((await readsList()).textContent).not.toMatch(/%/);
});

test("a read's plate format is said in words: its country, Unknown format, or nothing for an older read", async () => {
  const { api } = await box();
  renderPlates(api);
  // X000XX00 is generated from ru-car's sets, not a real plate; a Russian read is shown in Cyrillic.
  expect(within(await rowOf('Х000ХХ00')).getByText('Russia')).toBeInTheDocument();
  expect(within(await rowOf('XQ5507')).getByText('Unknown format')).toBeInTheDocument();
  const older = await rowOf('ZZ1001');
  expect(within(older).queryByText('Unknown format')).toBeNull();
  expect(within(older).queryByText('Russia')).toBeNull();
  // Words only: no percentage, no flag.
  expect((await readsList()).textContent).not.toMatch(/%|\p{Regional_Indicator}/u);
});

test('the plate formats setting offers every format of the formats file, by country and kind', () => {
  const spec = FIELDS['plates.formats'];
  if (spec?.control !== 'ranked') throw new Error('plates.formats is not a ranked list');
  const english = { t: i18next.t.bind(i18next), language: 'en' };
  expect(spec.choices(english).map((choice) => choice.value)).toEqual(
    formats.formats.map((format) => format.id),
  );
  expect(spec.choices(english)).toContainEqual({ value: 'ru-car', label: 'Russia, car' });
  expect(spec.empty(english)).toBe('None: every read is kept as unknown format');
  // The country follows the UI's language, as the read rows' does.
  expect(spec.choices({ ...english, language: 'de' })).toContainEqual({
    value: 'ru-car',
    label: 'Russland, car',
  });
});

test('a search sends the text as typed and says how each read matched', async () => {
  const { api, requests } = await box();
  const user = renderPlates(api);
  await readsList();

  await user.type(screen.getByRole('searchbox', { name: 'Search plates' }), 'ZZ1OO1{Enter}');

  await waitFor(() => {
    expect(requests).toContainEqual(expect.stringContaining('plates/reads?text=ZZ1OO1'));
  });
  const row = await rowOf('ZZ1001');
  expect(within(row).getByText('Similar characters')).toBeInTheDocument();
  expect(within(await readsList()).queryByText('QA2002')).toBeNull();
});

test('a part of a plate finds the reads holding it and marks where', async () => {
  const { api } = await box();
  const user = renderPlates(api);
  await readsList();

  await user.type(screen.getByRole('searchbox', { name: 'Search plates' }), 's5o{Enter}');

  const mark = await within(await readsList()).findByText('550', { selector: 'mark' });
  const row = mark.closest('li') as HTMLElement;
  expect(row).toHaveTextContent('XQ5507');
  expect(within(row).getByText('Part of the plate')).toBeInTheDocument();
  expect(within(await readsList()).queryByText('QA2002')).toBeNull();
});

test('a part one character off is found after the parts, said to be a near match and marked', async () => {
  const { api } = await box();
  const user = renderPlates(api);
  await readsList();

  await user.type(screen.getByRole('searchbox', { name: 'Search plates' }), 'q5517{Enter}');

  const mark = await within(await readsList()).findByText('Q5507', { selector: 'mark' });
  const row = mark.closest('li') as HTMLElement;
  expect(within(row).getByText('Near match, one character off')).toBeInTheDocument();
  expect(within(row).queryByText('Part of the plate')).toBeNull();
});

test('two characters are no part: only the whole-plate search', async () => {
  const { api } = await box();
  const { items } = await api.listPlateReads({ text: '55' });
  expect(items).toEqual([]);
});

test('add to list offers existing lists and a new one', async () => {
  const { api } = await box();
  const user = renderPlates(api);

  await user.click(within(await rowOf('QA2002')).getByRole('button', { name: 'Add to list' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add QA2002 to a list' });
  await chooseOption('List', 'New list…', user);
  await user.type(within(dialog).getByRole('textbox', { name: 'Name of the new list' }), 'VIP');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(await within(await rowOf('QA2002')).findByText('VIP')).toBeInTheDocument();
  expect((await api.listPlateLists()).map((list) => list.name)).toEqual(['Staff', 'VIP']);
});

test('a new list made before a refused add is kept and chosen: a second try makes no second list', async () => {
  let refusals = 1;
  const { api, requests } = await box({}, (request) => {
    if (!/^POST .*plates\/lists\/[^/]+\/members$/.test(request) || refusals === 0) return false;
    refusals -= 1;
    return true;
  });
  const user = renderPlates(api);

  await user.click(within(await rowOf('QA2002')).getByRole('button', { name: 'Add to list' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add QA2002 to a list' });
  await chooseOption('List', 'New list…', user);
  await user.type(within(dialog).getByRole('textbox', { name: 'Name of the new list' }), 'VIP');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  // Refused: the dialog stays, with the list it made chosen.
  await waitFor(() => {
    expect(within(dialog).getByRole('combobox', { name: 'List' })).toHaveTextContent('VIP');
  });
  expect(within(dialog).queryByRole('textbox', { name: 'Name of the new list' })).toBeNull();
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(refusals).toBe(0);
  expect(requests.filter((request) => /^POST .*plates\/lists$/.test(request))).toHaveLength(1);
  expect((await api.listPlateLists()).map((list) => list.name)).toEqual(['Staff', 'VIP']);
  expect(await within(await rowOf('QA2002')).findByText('VIP')).toBeInTheDocument();
});

test('a viewer of plates reads the lists and vehicles but adds and changes nothing', async () => {
  // Permissions layer 1: the tabs follow plates at view, the changes plates at manage.
  const { api } = await box({ as: 'view' });
  const viewer: Me = { ...VIEWER, features: { cases: 'view', plates: 'view' } };
  renderPlates(api, '', viewer);
  await rowOf('ZZ1001');
  expect(screen.queryByRole('button', { name: 'Add to list' })).toBeNull();
  cleanup();
  renderPlates(api, 'lists', viewer);
  expect(await screen.findByRole('region', { name: 'Staff' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'New list' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Rename' })).toBeNull();
  expect(screen.getByRole('tab', { name: 'Vehicles' })).toBeInTheDocument();
});

test('a user who manages plates adds a read to a list without being an administrator', async () => {
  const { api } = await box();
  renderPlates(api, '', { ...VIEWER, features: { cases: 'view', plates: 'manage' } });
  await rowOf('ZZ1001');
  expect(screen.getAllByRole('button', { name: 'Add to list' }).length).toBeGreaterThan(0);
});

test('a user without plates sees no lists or vehicles', async () => {
  const { api } = await box({ as: 'view' });
  renderPlates(api, '', { ...VIEWER, features: { cases: 'view', plates: 'none' } });
  expect(screen.queryByRole('tab', { name: 'Lists' })).toBeNull();
  expect(screen.queryByRole('tab', { name: 'Vehicles' })).toBeNull();
});

test('creating a list creates its filter, and the list links to it', async () => {
  const { api } = await box();
  const user = renderPlates(api, 'lists');

  await user.click(await screen.findByRole('button', { name: 'New list' }));
  const dialog = await screen.findByRole('dialog', { name: 'New list' });
  // The suggestions fill the name.
  await user.click(within(dialog).getByRole('button', { name: 'Blacklist' }));
  expect(within(dialog).getByRole('textbox', { name: 'Name' })).toHaveValue('Blacklist');
  await user.click(within(dialog).getByRole('button', { name: 'Create' }));

  const card = await screen.findByRole('region', { name: 'Blacklist' });
  const [made] = (await api.listPlateLists()).filter((list) => list.name === 'Blacklist');
  expect(made?.ruleId).toBeTruthy();
  // Whoever made it follows it, and its filter is a press away.
  expect(await within(card).findByRole('switch', { name: 'Notify me' })).toBeChecked();
  await user.click(within(card).getByRole('button', { name: 'More for Blacklist' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Open its filter' }));
  expect(window.location.hash).toBe(filterHref(made?.ruleId ?? ''));
});

test('a list is renamed, takes a plate, and is deleted after a confirmation', async () => {
  const { api } = await box();
  const user = renderPlates(api, 'lists');
  const card = await screen.findByRole('region', { name: 'Staff' });
  expect(await within(card).findByText('Grey van')).toBeInTheDocument();

  await user.click(within(card).getByRole('button', { name: 'More for Staff' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Rename' }));
  const rename = await screen.findByRole('dialog', { name: 'Rename Staff' });
  const name = within(rename).getByRole('textbox', { name: 'Name' });
  await user.clear(name);
  await user.type(name, 'Family');
  await user.click(within(rename).getByRole('button', { name: 'Save' }));
  const renamed = await screen.findByRole('region', { name: 'Family' });

  await user.click(within(renamed).getByRole('button', { name: 'Add a plate' }));
  const add = await screen.findByRole('dialog', { name: 'Add a plate to Family' });
  await user.type(within(add).getByRole('textbox', { name: 'Plate' }), 'KT3030');
  await user.type(within(add).getByRole('textbox', { name: 'Vehicle name' }), 'Blue car');
  await user.click(within(add).getByRole('button', { name: 'Add' }));
  expect(await within(renamed).findByText('Blue car')).toBeInTheDocument();

  await user.click(within(renamed).getByRole('button', { name: 'More for Family' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
  const confirm = await screen.findByRole('dialog', { name: 'Delete Family' });
  await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(screen.queryByRole('region', { name: 'Family' })).toBeNull();
  });
  expect(await api.listPlateLists()).toEqual([]);
});

test('a known vehicle is made with its plates, edited and deleted after a confirmation', async () => {
  const { api } = await box();
  const user = renderPlates(api, 'vehicles');
  await screen.findByRole('region', { name: 'Grey van' });

  await user.click(screen.getByRole('button', { name: 'New vehicle' }));
  const dialog = await screen.findByRole('dialog', { name: 'New vehicle' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Red truck');
  await user.type(within(dialog).getByRole('textbox', { name: 'Plates' }), 'KT3030{Enter}');
  await user.click(within(dialog).getByRole('button', { name: 'Create' }));
  const card = await screen.findByRole('region', { name: 'Red truck' });
  expect(within(card).getByText('KT3030')).toBeInTheDocument();

  await user.click(within(card).getByRole('button', { name: 'Edit' }));
  const edit = await screen.findByRole('dialog', { name: 'Edit Red truck' });
  const name = within(edit).getByRole('textbox', { name: 'Name' });
  await user.clear(name);
  await user.type(name, 'Red van');
  await user.click(within(edit).getByRole('button', { name: 'Save' }));
  const edited = await screen.findByRole('region', { name: 'Red van' });

  await user.click(within(edited).getByRole('button', { name: 'Delete' }));
  const confirm = await screen.findByRole('dialog', { name: 'Delete Red van' });
  await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(screen.queryByRole('region', { name: 'Red van' })).toBeNull();
  });
  expect((await api.listVehicles()).map((one) => one.name)).toEqual(['Grey van']);
});

test('no sideways scroll at 375 px: the reads are a list of rows, never a wide table', async () => {
  const { api } = await box();
  renderPlates(api);
  const list = await readsList();
  expect(screen.queryByRole('table')).toBeNull();
  expect(list).toHaveAttribute('data-phone', '');
});

test("a vehicle's card offers New filter to one who only views plates", async () => {
  const { api } = await box({ as: 'view' });
  const viewer: Me = { ...VIEWER, features: { cases: 'view', plates: 'view' } };
  const user = renderPlates(api, 'vehicles', viewer);
  const card = await screen.findByRole('region', { name: 'Grey van' });
  expect(within(card).queryByRole('button', { name: 'Edit' })).toBeNull();
  await user.click(await within(card).findByRole('button', { name: 'New filter for Grey van' }));
  expect(window.location.hash).toBe('#/events?newFilterFor=vehicle-van&newFilterName=Grey+van');
});

test('deleting a vehicle says what comes of any filter that names it, whatever is read of them', async () => {
  // Always, so that the open question never grows or shrinks while the filters are read.
  const words = 'Any filter that names Grey van stays, and finds nothing new for that name.';
  for (const slow of [false, true]) {
    const { api } = await box();
    if (slow) api.listFilters = () => new Promise(() => undefined);
    const user = renderPlates(api, 'vehicles', ADMIN_ME);
    const card = await screen.findByRole('region', { name: 'Grey van' });
    await user.click(within(card).getByRole('button', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog', { name: 'Delete Grey van' });
    expect(dialog).toHaveTextContent(words);
    cleanup();
  }
});

/** The server, one write of it never answered. */
const unanswered = (api: ApiClient, write: keyof ApiClient): ApiClient => ({
  ...api,
  [write]: () => new Promise(() => undefined),
});

test('a dialog that closes on its answer takes nothing while it saves, so nothing goes with it', async () => {
  const { api } = await box();
  const user = renderPlates(unanswered(api, 'createVehicle'), 'vehicles');
  await user.click(await screen.findByRole('button', { name: 'New vehicle' }));
  const vehicle = await screen.findByRole('dialog', { name: 'New vehicle' });
  const name = within(vehicle).getByRole('textbox', { name: 'Name' });
  await user.type(name, 'Red truck');
  await user.type(within(vehicle).getByRole('textbox', { name: 'Plates' }), 'KT3030{Enter}');
  await user.click(within(vehicle).getByRole('button', { name: 'Create' }));
  await user.type(name, ' 2');
  expect(name).toHaveValue('Red truck');
  expect(within(vehicle).getByRole('textbox', { name: 'Plates' })).toBeDisabled();
  cleanup();

  const again = renderPlates(unanswered(api, 'createPlateList'), 'lists');
  await again.click(await screen.findByRole('button', { name: 'New list' }));
  const list = await screen.findByRole('dialog', { name: 'New list' });
  const called = within(list).getByRole('textbox', { name: 'Name' });
  await again.type(called, 'Neighbours');
  await again.click(within(list).getByRole('button', { name: 'Create' }));
  await again.type(called, ' 2');
  expect(called).toHaveValue('Neighbours');
});
