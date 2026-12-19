import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { applyThemeChoice } from '../../theme';
import type { NetworkFacts } from '../../api/types';
import { Settings } from '../Settings';
import { NetworkFactsView } from './NetworkSection';

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/network';
});

afterEach(() => {
  applyThemeChoice('system');
});

function renderNetwork() {
  const box = createMockControlPlane(Date.now());
  const calls: string[] = [];
  const fetch: Fetch = (input, init) => {
    calls.push(
      `${init?.method ?? 'GET'} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim(),
    );
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { calls };
}

/** The row with this label: the tip it carries and the value it shows. */
function rowOf(form: HTMLElement, label: string) {
  const row = Array.from(form.querySelectorAll<HTMLElement>('[data-setting-row]')).find(
    (candidate) => candidate.querySelector('[id$="-label"]')?.textContent === label,
  );
  if (!row) throw new Error(`no row ${label}`);
  return {
    tip: row.querySelector('[role="tooltip"]')?.textContent ?? null,
    text: row.textContent,
  };
}

const networkForm = () => screen.findByRole('form', { name: 'Network' });

test('the network page shows the facts and the env variable of each start setting', async () => {
  renderNetwork();
  const form = await networkForm();
  await within(form).findByRole('row', { name: /eth0/ });

  expect(rowOf(form, 'Host name').text).toContain('bullseye');
  expect(rowOf(form, 'Container').text).toContain('Yes');
  expect(rowOf(form, 'Gateway').text).toContain('192.0.2.1');
  expect(rowOf(form, 'DNS servers').text).toContain('192.0.2.53');
  const interfaces = within(form).getByRole('table', { name: 'Network interfaces' });
  const eth0 = within(interfaces).getByRole('row', { name: /eth0/ });
  expect(eth0).toHaveTextContent('Up');
  expect(eth0).toHaveTextContent('02:00:5e:00:53:10');
  expect(eth0).toHaveTextContent('192.0.2.10');

  expect(rowOf(form, 'HTTPS port').text).toContain('8443');
  expect(rowOf(form, 'HTTPS port').tip).toContain('BULLSEYE_HTTPS_PORT');
  expect(rowOf(form, 'HTTPS port').tip).toContain('BULLSEYE_PUBLIC_HTTPS_PORT');
  expect(rowOf(form, 'HTTP port').tip).toContain('BULLSEYE_HTTP_PORT');
  expect(rowOf(form, 'Plain HTTP').text).toContain('Off');
  expect(rowOf(form, 'Plain HTTP').tip).toContain('BULLSEYE_PLAIN_HTTP');
  expect(rowOf(form, 'Proxy mode').tip).toContain('BULLSEYE_PROXY');
  expect(rowOf(form, 'Base path').tip).toContain('BULLSEYE_BASE_PATH');
  expect(rowOf(form, 'Trusted proxies').tip).toContain('BULLSEYE_TRUSTED_PROXIES');
  expect(rowOf(form, 'Host names').tip).toContain('BULLSEYE_HOSTNAMES');
  expect(rowOf(form, 'Certificate addresses').tip).toContain('BULLSEYE_CERT_ADDRESSES');
  // Nothing a start setting is is a field: only the public address can be typed.
  expect(within(form).getAllByRole('textbox')).toHaveLength(1);
});

test('the public address is saved through the settings api and refused with the server’s message when invalid', async () => {
  const user = userEvent.setup();
  const { calls } = renderNetwork();
  const form = await networkForm();
  const field = within(form).getByRole('textbox', { name: 'Public address' });
  expect(rowOf(form, 'Public address').tip).toContain('Leave it empty');

  await user.type(field, 'http://nvr.example.com');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(field).toBeInvalid();
  });
  expect(form).toHaveTextContent(/https/i);

  await user.clear(field);
  await user.type(field, 'https://nvr.example.com/box');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  });
  const patches = calls.filter((call) => call.startsWith('PATCH'));
  expect(patches.at(-1)).toContain('"network.public_url":"https://nvr.example.com/box"');
  expect(field).toHaveValue('https://nvr.example.com/box');
});

test('the connectivity check shows each target’s result', async () => {
  const user = userEvent.setup();
  renderNetwork();
  await networkForm();
  expect(screen.queryByRole('list', { name: 'Connection results' })).not.toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Check connections' }));

  const results = await screen.findByRole('list', { name: 'Connection results' });
  const items = within(results).getAllByRole('listitem');
  expect(items.map((item) => item.textContent)).toEqual([
    expect.stringContaining('Push service: Google'),
    expect.stringContaining('Push service: Mozilla'),
    expect.stringContaining('Push service: Apple'),
    expect.stringContaining('Push service: Microsoft'),
    expect.stringContaining('Mail server'),
  ]);
  expect(items[4]).toHaveTextContent('Not configured');
  expect(items[0]).toHaveTextContent('Reachable');
  expect(items[2]).toHaveTextContent('Not reachable');
  expect(items[2]).toHaveTextContent('No answer within 5 s.');
});

test('the settings search finds the public address and DNS', async () => {
  window.location.hash = '#/settings?q=public%20address';
  renderNetwork();
  const found = await screen.findByRole('list', { name: 'Settings found' });
  expect(within(found).getAllByRole('link')[0]).toHaveTextContent('Network › Public address');

  act(() => {
    window.location.hash = '#/settings?q=DNS';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
  await waitFor(() => {
    expect(
      within(screen.getByRole('list', { name: 'Settings found' })).getAllByRole('link')[0],
    ).toHaveTextContent('Network');
  });
  // The card draws once the facts are in; the matched word is marked inside the label.
  await waitFor(() => {
    expect(document.querySelector('[data-search-hit]')).toHaveTextContent('DNS servers');
  });
});

test('the certificate for phones has a download link and the fingerprint grouped in pairs', async () => {
  renderNetwork();
  const form = await networkForm();
  const download = await within(form).findByRole('link', { name: 'Download' });

  expect(download).toHaveAttribute('href', 'api/v1/network/ca.crt');
  expect(download).not.toHaveAttribute('download');
  const row = rowOf(form, 'Certificate for phones');
  expect(row.tip).toContain('local-ca.pfx');
  expect(row.text).toContain('3F:1A:9C:0D:52:E7:B8:6A');
  expect(
    within(form).getByRole('img', { name: /^SHA-256 fingerprint: 3F:1A:9C:0D:/ }),
  ).toBeInTheDocument();
});

function factsWith(change: Partial<NetworkFacts>): NetworkFacts {
  return {
    hostname: 'bullseye',
    inContainer: true,
    interfaces: [],
    gateways: [],
    dnsServers: [],
    httpsPort: 8443,
    httpPort: 8080,
    plainHttp: false,
    proxyMode: false,
    basePath: '/',
    trustedProxies: [],
    hostnames: [],
    certificateAddresses: [],
    publicUrl: null,
    certificate: 'local',
    localCa: null,
    ...change,
  };
}

test('with plain HTTP on, the page says whom it is for', () => {
  render(
    <ApiContext value={createApiClient()}>
      <NetworkFactsView facts={factsWith({ plainHttp: true })} failed={false} retry={() => {}} />
    </ApiContext>,
  );
  expect(screen.getByText('On, for the local network only')).toBeInTheDocument();
});

test('with the user’s own certificate or behind a proxy there is nothing for phones to download', () => {
  const { rerender } = render(
    <ApiContext value={createApiClient()}>
      <NetworkFactsView facts={factsWith({ certificate: 'own' })} failed={false} retry={() => {}} />
    </ApiContext>,
  );
  expect(screen.getByText('Your own certificate is in use')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Download' })).not.toBeInTheDocument();

  rerender(
    <ApiContext value={createApiClient()}>
      <NetworkFactsView
        facts={factsWith({ certificate: 'proxy', proxyMode: true, httpsPort: null })}
        failed={false}
        retry={() => {}}
      />
    </ApiContext>,
  );
  expect(screen.getByText('Your reverse proxy’s certificate is in use')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Download' })).not.toBeInTheDocument();
});
