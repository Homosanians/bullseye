import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { meets } from '../../api/permissions';
import type { Case, Me } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { chooseOption } from '../../test/chooseOption';
import { AREAS } from '../areas';
import { Cases } from '../Cases';
import { AddToCaseButton, AddToCaseDialog } from './AddToCaseDialog';
import { fromLocalInput, toLocalInput } from './caseText';
import { CasePage } from './CasePage';

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

const casesArea = AREAS.find((area) => area.id === 'cases');
if (!casesArea) throw new Error('The Cases area is missing');

/** The mocked box with every request noted. `change` may rewrite an answer, for a user the mock lacks. */
function box(change?: (method: string, url: string, body: unknown) => unknown) {
  const mock = createMockControlPlane(Date.now(), {});
  const requests: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    requests.push(`${method} ${input}`);
    const answer = await mock.fetch(input, init);
    if (!change || !answer.ok || answer.status === 204) return answer;
    const body = change(method, input, (await answer.json()) as unknown);
    return new Response(JSON.stringify(body), {
      status: answer.status,
      headers: { 'Content-Type': 'application/json' },
    });
  };
  const api = createApiClient({ fetch });
  return { api, requests };
}

function renderWith(api: ApiClient, ui: React.ReactNode, me: Me = ADMIN_ME) {
  return render(
    <ApiContext value={api}>
      <AsAdmin me={me}>{ui}</AsAdmin>
    </ApiContext>,
  );
}

const noRewrite = (_method: string, url: string, body: unknown, canShare = true) =>
  url.endsWith('cases/shed-break-in') ? { ...(body as Case), canShare } : body;

test('the cases list shows each case and the empty state when there are none', async () => {
  const { api } = box();
  const first = renderWith(api, <Cases area={casesArea} path="" />);
  const table = await screen.findByRole('table', { name: 'Cases' });
  expect(within(table).getByRole('link', { name: 'Shed break-in' })).toHaveAttribute(
    'href',
    '#/cases/shed-break-in',
  );
  expect(within(table).getByRole('link', { name: 'Parcel' })).toBeInTheDocument();
  const row = within(table).getByRole('row', { name: /Shed break-in/ });
  expect(row).toHaveTextContent('Open');
  expect(row).toHaveTextContent('3');
  first.unmount();

  await api.deleteCase('shed-break-in');
  await api.deleteCase('parcel');
  renderWith(api, <Cases area={casesArea} path="" />);
  expect(await screen.findByText('Add clips')).toBeInTheDocument();
  expect(screen.getByText('Write notes')).toBeInTheDocument();
  expect(screen.getByText('Share')).toBeInTheDocument();
  expect(
    screen.getByText(
      'Collect clips from the timeline into a case, note what each shows, and share or download it.',
    ),
  ).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /New case/ })).toBeInTheDocument();
});

test('a case page shows clips oldest first with their notes and saves a note on blur', async () => {
  const user = userEvent.setup();
  const { api, requests } = box();
  renderWith(api, <CasePage caseId="shed-break-in" />);

  const notes = await screen.findAllByRole<HTMLInputElement>('textbox', {
    name: /^Note for the clip/,
  });
  expect(notes.map((note) => note.value)).toEqual(['The door opens.', '', 'Leaves by the gate.']);
  expect(
    screen.getByText('Footage in a case is kept until you remove it from the case.'),
  ).toBeInTheDocument();

  await user.click(notes[1] as HTMLInputElement);
  await user.type(notes[1] as HTMLInputElement, 'A second angle');
  // Nothing is sent while typing.
  expect(requests.filter((request) => request.startsWith('PATCH'))).toEqual([]);
  await user.tab();

  await waitFor(() => {
    expect(requests).toContain('PATCH api/v1/cases/shed-break-in/clips/clip-2');
  });
  const kept = await api.getCase('shed-break-in');
  expect(kept.clips.map((clip) => clip.note)).toEqual([
    'The door opens.',
    'A second angle',
    'Leaves by the gate.',
  ]);
  expect(notes[1]).toHaveValue('A second angle');
  const playLinks = screen.getAllByRole('link', { name: /^Play the clip/ });
  expect(playLinks[0]).toHaveAttribute('href', expect.stringMatching(/^#\/live\/shed\?at=\d+$/));
});

test('download and share are offered only when every camera may be downloaded', async () => {
  const allowed = box();
  const first = renderWith(allowed.api, <CasePage caseId="shed-break-in" />);
  const link = await screen.findByRole('link', { name: 'Download' });
  expect(link).toHaveAttribute('href', 'api/v1/cases/shed-break-in/download');
  expect(await screen.findByRole('button', { name: 'Create link' })).toBeInTheDocument();
  first.unmount();

  const refused = box((method, url, body) => noRewrite(method, url, body, false));
  renderWith(refused.api, <CasePage caseId="shed-break-in" />);
  await screen.findByRole('textbox', { name: 'Case title' });
  expect(screen.queryByRole('link', { name: 'Download' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Create link' })).toBeNull();
  expect(
    screen.getByText('You may share only cases whose every camera you may download from.'),
  ).toBeInTheDocument();
});

test('creating a share link shows it once with the reach sentence', async () => {
  const user = userEvent.setup();
  const { api } = box();
  const view = renderWith(api, <CasePage caseId="shed-break-in" />);
  await screen.findByRole('button', { name: 'Create link' });

  await chooseOption('Devices that may open it', '3', user);
  await user.click(screen.getByRole('button', { name: 'Create link' }));

  const field = await screen.findByRole<HTMLInputElement>('textbox', { name: 'Share link' });
  expect(field.value).toContain('/#/share/');
  expect(field).toHaveAttribute('readonly');
  expect(
    screen.getByText(
      'Anyone with this link can watch these clips until it expires, on at most 3 devices, if they can reach this box: on your network, over your VPN or through your own proxy.',
    ),
  ).toBeInTheDocument();
  const token = field.value.slice(field.value.indexOf('/#/share/') + 9);

  // Shown once: the page that reads the case again has no way to show it.
  view.unmount();
  renderWith(api, <CasePage caseId="shed-break-in" />);
  await screen.findByRole('button', { name: 'Create link' });
  expect(screen.queryByRole('textbox', { name: 'Share link' })).toBeNull();
  expect(document.body.innerHTML).not.toContain(token);
  expect(JSON.stringify(await api.getCase('shed-break-in'))).not.toContain(token);
});

test('revoking a link marks it revoked', async () => {
  const user = userEvent.setup();
  const { api } = box();
  renderWith(api, <CasePage caseId="shed-break-in" />);

  const list = await screen.findByRole('list', { name: 'Share links' });
  expect(within(list).getByText('Active')).toBeInTheDocument();
  await user.click(within(list).getByRole('button', { name: /^Revoke/ }));

  await waitFor(() => {
    expect(within(list).getByText('Revoked')).toBeInTheDocument();
  });
  expect(within(list).queryByRole('button', { name: /^Revoke/ })).toBeNull();
  expect((await api.getCase('shed-break-in')).shares[0]?.state).toBe('revoked');
});

test('add to case fills the times around the playhead and adds to a new case', async () => {
  const user = userEvent.setup();
  const { api } = box();
  const playhead = Date.parse('2026-10-22T14:03:10.000Z');
  const onAdded = vi.fn();
  renderWith(
    api,
    <AddToCaseDialog
      cameraId="shed"
      cameraName="Shed"
      playheadMs={playhead}
      stream="sub"
      onClose={vi.fn()}
      onAdded={onAdded}
    />,
  );

  const start = await screen.findByLabelText<HTMLInputElement>('Start');
  const end = screen.getByLabelText<HTMLInputElement>('End');
  expect(start.value).toBe(toLocalInput(playhead - 30_000));
  expect(end.value).toBe(toLocalInput(playhead + 30_000));
  expect(screen.getByText(/Shed, LQ\./)).toBeInTheDocument();
  expect(screen.getByText(/Footage in a case is kept until the case is deleted\./)).toBeVisible();

  await chooseOption('Case', 'New case…', user);
  await user.type(screen.getByLabelText('Title of the new case'), 'Late visitor');
  await user.type(screen.getByLabelText('Note'), 'Walks up the path');
  await user.click(screen.getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(onAdded).toHaveBeenCalledTimes(1);
  });
  const added = onAdded.mock.calls[0]?.[0] as { caseId: string; title: string };
  expect(added.title).toBe('Late visitor');
  const made = await api.getCase(added.caseId);
  expect(made.clips).toHaveLength(1);
  expect(made.clips[0]).toMatchObject({
    cameraId: 'shed',
    stream: 'sub',
    note: 'Walks up the path',
  });
  expect(Date.parse(made.clips[0]?.start ?? '')).toBe(playhead - 30_000);
  expect(Date.parse(made.clips[0]?.end ?? '')).toBe(playhead + 30_000);
});

test('a clip over six hours is refused with the server’s message', async () => {
  const user = userEvent.setup();
  const { api } = box();
  const playhead = Date.parse('2026-10-22T14:03:10.000Z');
  const onAdded = vi.fn();
  renderWith(
    api,
    <AddToCaseDialog
      cameraId="shed"
      cameraName="Shed"
      playheadMs={playhead}
      stream="main"
      onClose={vi.fn()}
      onAdded={onAdded}
    />,
  );
  const end = await screen.findByLabelText<HTMLInputElement>('End');
  await waitFor(() => {
    expect(screen.getByRole('combobox', { name: 'Case' })).toBeEnabled();
  });
  fireEvent.change(end, { target: { value: toLocalInput(playhead + 7 * 3_600_000) } });
  expect(fromLocalInput(end.value)).toBe(playhead + 7 * 3_600_000);
  await user.click(screen.getByRole('button', { name: 'Add' }));

  expect(await screen.findByText('A clip lasts 1 second to 6 hours')).toBeInTheDocument();
  expect(onAdded).not.toHaveBeenCalled();
});

test('a live-only user has no add-to-case button and no cases area', () => {
  const liveOnly: Me = {
    ...ADMIN_ME,
    id: 'ben',
    name: 'Ben',
    isAdmin: false,
    level: 'liveOnly',
    permissions: ['live'],
  };
  const { api } = box();
  renderWith(
    api,
    <AddToCaseButton cameraId="shed" cameraName="Shed" playheadMs={1} stream="main" />,
    liveOnly,
  );
  expect(screen.queryByRole('button', { name: 'Add to case' })).toBeNull();
  expect(meets(liveOnly, casesArea.needs)).toBe(false);
  expect(meets(ADMIN_ME, casesArea.needs)).toBe(true);
});
