import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { AdoptModal } from './AdoptModal';
import { takeLogin } from './streamLogin';

test.each([
  ['rtsp://viewer:secret@192.0.2.80/main', 'rtsp://192.0.2.80/main', 'viewer', 'secret'],
  ['rtsp://viewer:p@ss:w0rd@192.0.2.80/main', 'rtsp://192.0.2.80/main', 'viewer', 'p@ss:w0rd'],
  [
    'rtsp://viewer:p%40ss%2F1@192.0.2.80:554/main',
    'rtsp://192.0.2.80:554/main',
    'viewer',
    'p@ss/1',
  ],
])('a login before the host leaves the link: %s', (typed, address, username, password) => {
  expect(takeLogin(typed)).toEqual({ address, username, password, from: 'host' });
});

test('a user name alone in the query is taken out too', () => {
  expect(takeLogin('rtsps://192.0.2.80:322/main?user=admin')).toEqual({
    address: 'rtsps://192.0.2.80:322/main?user={username}',
    username: 'admin',
    password: '',
    from: 'query',
  });
});

test('a login in the query gives way to placeholders', () => {
  expect(takeLogin('rtsp://192.0.2.80/live?user=viewer&pwd=p%26ss&channel=1')).toEqual({
    address: 'rtsp://192.0.2.80/live?user={username}&pwd={password}&channel=1',
    username: 'viewer',
    password: 'p&ss',
    from: 'query',
  });
});

test.each([
  'rtsp://192.0.2.80/main',
  'rtsp://192.0.2.80/main?channel=1',
  'rtsp://admin:12#34@192.0.2.80/x',
  'rtsp://admin:12/34@192.0.2.80/x',
  'rtsp://192.0.2.80/main?password=a&password=b',
  'rtsp://192.0.2.80/live?user={username}&pwd={password}',
  'http://viewer:secret@192.0.2.80/',
])('a link without a login to take out is left alone: %s', (typed) => {
  expect(takeLogin(typed)).toBeNull();
});

function renderManual() {
  const box = createMockControlPlane();
  const bodies: string[] = [];
  const recording: Fetch = (input, init) => {
    if (input.endsWith('adoptions/manual') && typeof init?.body === 'string')
      bodies.push(init.body);
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch: recording })}>
      <AdoptModal onClose={vi.fn()} onAdopted={vi.fn()} />
    </ApiContext>,
  );
  return bodies;
}

test('a login typed into a link is taken out into the login fields, said so, and sent apart', async () => {
  const user = userEvent.setup();
  const bodies = renderManual();
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(within(find).getByRole('button', { name: 'Camera without ONVIF' }));
  const manual = screen.getByRole('dialog', { name: 'Add by stream address' });

  await user.type(within(manual).getByLabelText('Name', { exact: true }), 'Old cam');
  await user.type(
    within(manual).getByLabelText('Main stream address'),
    'rtsp://viewer:p@ss:w0rd@192.0.2.80/main',
  );
  await user.tab();

  expect(within(manual).getByLabelText('Main stream address')).toHaveValue(
    'rtsp://192.0.2.80/main',
  );
  expect(within(manual).getByLabelText('Camera username (optional)')).toHaveValue('viewer');
  expect(within(manual).getByLabelText('Camera password (optional)')).toHaveValue('p@ss:w0rd');
  // The note is a live region, filled after it renders.
  await waitFor(() => {
    expect(manual).toHaveTextContent(
      'The login was taken out of the link and put in the login fields.',
    );
  });

  await user.click(within(manual).getByRole('button', { name: 'Continue' }));
  await screen.findByRole('dialog', { name: 'Test streams' });
  expect(JSON.parse(bodies[0] ?? '{}')).toMatchObject({
    mainAddress: 'rtsp://192.0.2.80/main',
    username: 'viewer',
    password: 'p@ss:w0rd',
  });
});

test('a login in the query is taken out at the send too, leaving its placeholders', async () => {
  const user = userEvent.setup();
  const bodies = renderManual();
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(within(find).getByRole('button', { name: 'Camera without ONVIF' }));
  const manual = screen.getByRole('dialog', { name: 'Add by stream address' });

  await user.type(within(manual).getByLabelText('Name', { exact: true }), 'Old cam');
  await user.type(
    within(manual).getByLabelText('Main stream address'),
    'rtsp://192.0.2.80/live?user=viewer&pwd=s3cret',
  );
  await user.keyboard('{Enter}');

  await screen.findByRole('dialog', { name: 'Test streams' });
  expect(JSON.parse(bodies[0] ?? '{}')).toMatchObject({
    mainAddress: 'rtsp://192.0.2.80/live?user={username}&pwd={password}',
    username: 'viewer',
    password: 's3cret',
  });
});
