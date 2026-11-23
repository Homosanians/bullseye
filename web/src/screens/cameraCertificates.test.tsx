import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import {
  createMockControlPlane,
  MOCK_CAMERA_CERTIFICATE,
  MOCK_CHANGED_CERTIFICATE,
  type MockControlPlane,
} from '../api/mock';
import { PROBLEM_CERTIFICATE_NOT_SHOWN, type CameraCertificate } from '../api/types';
import { parseRoute } from '../navigation';
import { AdoptModal, MULTICAST_OFF, NETWORK_SCAN_NO_RANGE } from './AdoptModal';
import { fingerprintLines } from './CertificateFacts';
import { Devices } from './Devices';
import {
  CERTIFICATE_CHANGED,
  CERTIFICATE_CHANGED_REQUIRE_TRUSTED,
  CERTIFICATE_REFUSED,
} from './devices/DeviceOverview';
import { Settings } from './Settings';

/*
 * Settings for adding cameras (Task 50): certificate trust for HTTPS cameras in the
 * wizard, in the camera panel and in Settings › Cameras, and the search strategy
 * that Add camera follows when it opens. The mock's Loft answers ONVIF over HTTPS on 443 at
 * 198.51.100.40 with a made-up self-signed certificate.
 */

interface Call {
  method: string;
  path: string;
  body: string | null;
}

/** The mock, recording each request, except where `reply` answers it itself. */
function recorder(box: MockControlPlane, reply?: (call: Call) => Response | undefined) {
  const calls: Call[] = [];
  const fetch: Fetch = (input, init) => {
    const call = {
      method: init?.method ?? 'GET',
      path: input.replace(/^api\/v1\//, ''),
      body: typeof init?.body === 'string' ? init.body : null,
    };
    calls.push(call);
    const answer = reply?.(call);
    return answer ? Promise.resolve(answer) : box.fetch(input, init);
  };
  return { calls, client: createApiClient({ fetch }) };
}

const problem = (status: number, body: object) =>
  new Response(JSON.stringify({ status, title: 'x', ...body }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

/** How a fingerprint is read out: its label, then the grouped hex. */
const readOut = (label: string, certificate: CameraCertificate) =>
  `${label}: ${fingerprintLines(certificate.sha256).join(':')}`;

/** A third certificate, for a camera that changed its certificate again meanwhile. Made up. */
const THIRD: CameraCertificate = {
  sha256: 'C0FFEE00112233445566778899AABBCCDDEEFF00112233445566778899AABBCC',
  subject: 'CN=Loft camera, O=Simulated',
  notBefore: '2026-10-20T00:00:00.000Z',
  notAfter: '2036-10-20T00:00:00.000Z',
};

// ---------- The wizard ----------

function renderWizard(box = createMockControlPlane()) {
  const { calls, client } = recorder(box);
  render(
    <ApiContext value={client}>
      <AdoptModal onClose={vi.fn()} onAdopted={vi.fn()} />
    </ApiContext>,
  );
  return { calls, box };
}

async function probeLoft(user: ReturnType<typeof userEvent.setup>) {
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.type(within(find).getByLabelText('Add by address'), '198.51.100.40');
  await user.click(within(find).getByRole('button', { name: 'Find' }));
  return find;
}

test('an HTTPS camera shows its grouped fingerprint, subject and dates before any login, and is trusted on confirmation', async () => {
  const user = userEvent.setup();
  const { calls } = renderWizard();
  await probeLoft(user);

  const trust = await screen.findByRole('dialog', { name: "Check the camera's certificate" });
  expect(
    within(trust).getByLabelText(readOut('SHA-256 fingerprint', MOCK_CAMERA_CERTIFICATE)),
  ).toBeVisible();
  // Lines of eight pairs, as browsers show a fingerprint.
  expect(trust).toHaveTextContent('3F:1A:9C:0B:7D:2E:4F:60');
  expect(trust).toHaveTextContent('CN=Loft camera, O=Simulated');
  expect(trust).toHaveTextContent('Jan 1, 2026 – Jan 1, 2036');
  expect(calls.some((call) => call.path.startsWith('adoptions'))).toBe(false);

  await user.click(within(trust).getByRole('button', { name: 'Trust this certificate' }));

  const login = await screen.findByRole('dialog', { name: 'New camera found' });
  expect(login).toHaveTextContent('198.51.100.40');
  const sent = calls.find(
    (call) => call.method === 'POST' && call.path === 'discovery/cameras/found-loft/certificate',
  );
  // The body only names the certificate meant; what is trusted is what the box saw.
  expect(sent?.body).toBe(JSON.stringify({ sha256: MOCK_CAMERA_CERTIFICATE.sha256 }));
});

test('an HTTPS camera picked from a scan shows its certificate before the login step', async () => {
  const user = userEvent.setup();
  const { calls } = renderWizard();
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await within(find).findByRole('button', { name: /Barn/ });
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  await user.click(await within(find).findByRole('button', { name: /Loft/ }, { timeout: 8000 }));

  const trust = await screen.findByRole('dialog', { name: "Check the camera's certificate" });
  expect(trust).toHaveTextContent('3F:1A:9C:0B:7D:2E:4F:60');
  expect(screen.queryByRole('dialog', { name: 'New camera found' })).toBeNull();
  expect(calls.some((call) => call.path.startsWith('adoptions'))).toBe(false);
});

test('while a picked HTTPS camera is checked the wizard says so, and a second pick starts no second check', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const calls: Call[] = [];
  let release: () => void = () => undefined;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  const fetch: Fetch = async (input, init) => {
    const path = input.replace(/^api\/v1\//, '');
    calls.push({ method: init?.method ?? 'GET', path, body: null });
    if (path === 'discovery/probe') await held;
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AdoptModal onClose={vi.fn()} onAdopted={vi.fn()} />
    </ApiContext>,
  );
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await within(find).findByRole('button', { name: /Barn/ });
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  const loft = await within(find).findByRole('button', { name: /Loft/ }, { timeout: 8000 });

  await user.click(loft);
  // The wait is on the picked row (README rule 24): past --motion-busy-delay its spinner over its
  // kept words, aria-busy; the other rows are off meanwhile; no words say so.
  await waitFor(() => {
    expect(within(find).getByRole('button', { name: /Barn/ })).toBeDisabled();
  });
  expect(loft).toBeEnabled();
  expect(loft).not.toHaveAttribute('aria-busy');
  act(() => {
    fireEvent(loft, new Event('webkitAnimationEnd', { bubbles: true }));
  });
  expect(loft).toHaveAttribute('aria-busy', 'true');
  expect(loft.querySelector('[data-spinner]')).not.toBeNull();
  expect(within(find).queryByText(/Checking/)).toBeNull();
  await user.click(loft);
  await user.click(within(find).getByRole('button', { name: /Barn/ }));
  expect(calls.filter((call) => call.path === 'discovery/probe')).toHaveLength(1);

  release();
  expect(
    await screen.findByRole('dialog', { name: "Check the camera's certificate" }),
  ).toBeVisible();
  expect(calls.filter((call) => call.path === 'discovery/probe')).toHaveLength(1);
});

test('with the network scan on but no network to scan, Add camera says why nothing was scanned', async () => {
  const box = createMockControlPlane();
  const { client, calls } = recorder(box, (call) =>
    call.method === 'GET' && call.path === 'discovery/networks'
      ? new Response(
          JSON.stringify({
            suggested: null,
            networks: [],
            inContainer: true,
            multicast: true,
            scanOnOpen: false,
            networkScan: true,
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        )
      : undefined,
  );
  render(
    <ApiContext value={client}>
      <AdoptModal onClose={vi.fn()} onAdopted={vi.fn()} />
    </ApiContext>,
  );
  const find = await screen.findByRole('dialog', { name: 'Add camera' });

  expect(await within(find).findByText(NETWORK_SCAN_NO_RANGE)).toBeVisible();
  expect(calls.some((call) => call.method === 'POST' && call.path === 'discovery/scan')).toBe(
    false,
  );
});

test('with a trusted certificate required, the wizard says why the camera cannot be added and offers no trust', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { client } = recorder(box);
  const settings = await client.getSettings();
  await client.updateSettings({
    values: { 'cameras.tls_trust': 'require_trusted' },
    revision: settings.revision,
  });
  renderWizard(box);
  const find = await probeLoft(user);

  const refusal = await within(find).findByRole('alert');
  expect(refusal).toHaveTextContent("The camera's certificate is not trusted");
  expect(refusal).toHaveTextContent('Trust on first use');
  expect(screen.queryByRole('button', { name: 'Trust this certificate' })).toBeNull();
  expect(screen.queryByRole('dialog', { name: "Check the camera's certificate" })).toBeNull();
});

test('with multicast discovery off, opening Add camera sends no WS-Discovery probe and says so', async () => {
  const box = createMockControlPlane();
  const { client } = recorder(box);
  const settings = await client.getSettings();
  await client.updateSettings({
    values: { 'discovery.multicast': false },
    revision: settings.revision,
  });
  const { calls } = renderWizard(box);
  const find = await screen.findByRole('dialog', { name: 'Add camera' });

  expect(await within(find).findByText(MULTICAST_OFF)).toBeVisible();
  expect(calls.some((call) => call.method === 'GET' && call.path === 'discovery/cameras')).toBe(
    false,
  );
  expect(calls.some((call) => call.path === 'discovery/scan')).toBe(false);
});

test('with the network scan off, opening Add camera starts no scan', async () => {
  const { calls } = renderWizard();
  await within(await screen.findByRole('dialog', { name: 'Add camera' })).findByRole('button', {
    name: /Barn/,
  });
  expect(calls.some((call) => call.method === 'POST' && call.path === 'discovery/scan')).toBe(
    false,
  );
});

test('with the network scan on, opening Add camera starts it, and it can be cancelled', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { client } = recorder(box);
  const settings = await client.getSettings();
  await client.updateSettings({
    values: { 'discovery.network_scan': true, 'discovery.network_scan_range': '198.51.100.0/24' },
    revision: settings.revision,
  });
  const { calls } = renderWizard(box);
  const find = await screen.findByRole('dialog', { name: 'Add camera' });

  await waitFor(() => {
    expect(
      calls.find((call) => call.method === 'POST' && call.path === 'discovery/scan')?.body,
    ).toBe(JSON.stringify({ kind: 'network', range: '198.51.100.0/24' }));
  });
  await user.click(await within(find).findByRole('button', { name: 'Cancel scan' }));
  await waitFor(() => {
    expect(calls.some((call) => call.method === 'DELETE' && call.path === 'discovery/scan')).toBe(
      true,
    );
  });
});

// ---------- The camera panel ----------

function Routed() {
  const hash = useSyncExternalStore(
    (onChange) => {
      window.addEventListener('hashchange', onChange);
      return () => {
        window.removeEventListener('hashchange', onChange);
      };
    },
    () => window.location.hash,
  );
  return <Devices path={parseRoute(hash).path} />;
}

async function openGate(box: MockControlPlane, reply?: (call: Call) => Response | undefined) {
  const user = userEvent.setup();
  window.history.replaceState(null, '', '#/devices');
  const { calls } = (() => {
    const made = recorder(box, reply);
    render(
      <ApiContext value={made.client}>
        <Routed />
      </ApiContext>,
    );
    return made;
  })();
  const table = await screen.findByRole('table', { name: 'Devices' });
  await user.click(within(table).getByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  return { user, panel, calls };
}

beforeEach(() => {
  window.history.replaceState(null, '', '#/');
});

test('a changed certificate shows the old and new fingerprints, and trusting the new one clears the alert', async () => {
  const box = createMockControlPlane();
  box.changeDeviceCertificate('gate');
  const { user, panel, calls } = await openGate(box);

  expect(await within(panel).findByText(CERTIFICATE_CHANGED)).toBeVisible();
  expect(panel).toHaveTextContent('Changed, not trusted yet');
  expect(await box.fetch('api/v1/health').then((answer) => answer.text())).toContain(
    'camera-certificate-changed',
  );
  await user.click(within(panel).getByRole('button', { name: 'Trust the new certificate' }));

  const dialog = screen.getByRole('dialog', { name: 'Trust the new certificate?' });
  const old = within(dialog).getByRole('region', { name: 'Trusted certificate' });
  const fresh = within(dialog).getByRole('region', { name: 'New certificate' });
  expect(
    within(old).getByLabelText(readOut('Old SHA-256 fingerprint', MOCK_CAMERA_CERTIFICATE)),
  ).toBeVisible();
  expect(
    within(fresh).getByLabelText(readOut('New SHA-256 fingerprint', MOCK_CHANGED_CERTIFICATE)),
  ).toBeVisible();
  expect(fresh).toHaveTextContent('Oct 1, 2026 – Oct 1, 2036');

  await user.click(within(dialog).getByRole('button', { name: 'Trust the new certificate' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(
    calls.find((call) => call.method === 'POST' && call.path === 'devices/gate/certificate')?.body,
  ).toBe(JSON.stringify({ sha256: MOCK_CHANGED_CERTIFICATE.sha256 }));
  await waitFor(() => {
    expect(within(panel).queryByText(CERTIFICATE_CHANGED)).not.toBeInTheDocument();
  });
  expect(panel).toHaveTextContent('Trusted, A0:7C:55:E1:B2:D3:C4:F5…');
  const health = await box.fetch('api/v1/health').then((answer) => answer.text());
  expect(health).not.toContain('camera-certificate-changed');
});

test('a certificate refused by the require-trusted setting is not called a change, and offers no trust', async () => {
  const box = createMockControlPlane();
  box.refuseDeviceCertificate('gate');
  const { panel } = await openGate(box);

  expect(await within(panel).findByText(CERTIFICATE_REFUSED)).toBeVisible();
  expect(within(panel).queryByText(CERTIFICATE_CHANGED)).not.toBeInTheDocument();
  expect(panel).toHaveTextContent('Refused by the setting');
  expect(panel).not.toHaveTextContent('Changed, not trusted yet');
  expect(
    within(panel).queryByRole('button', { name: 'Trust the new certificate' }),
  ).not.toBeInTheDocument();
  const health = await box.fetch('api/v1/health').then((answer) => answer.text());
  expect(health).toContain('camera-certificate-untrusted');
  expect(health).not.toContain('camera-certificate-changed');
});

test('a camera that changed its certificate again meanwhile shows the newer one, and that one is trusted', async () => {
  const box = createMockControlPlane();
  box.changeDeviceCertificate('gate');
  let first = true;
  const { user, panel, calls } = await openGate(box, (call) => {
    if (call.method !== 'POST' || call.path !== 'devices/gate/certificate' || !first)
      return undefined;
    first = false;
    return problem(409, {
      type: PROBLEM_CERTIFICATE_NOT_SHOWN,
      title: 'That is not the certificate the camera presents',
      certificate: THIRD,
    });
  });
  await user.click(await within(panel).findByRole('button', { name: 'Trust the new certificate' }));
  const dialog = screen.getByRole('dialog', { name: 'Trust the new certificate?' });
  await user.click(within(dialog).getByRole('button', { name: 'Trust the new certificate' }));

  expect(
    await within(dialog).findByLabelText(readOut('New SHA-256 fingerprint', THIRD)),
  ).toBeVisible();
  expect(dialog).toHaveTextContent('The camera changed its certificate again');
  await user.click(within(dialog).getByRole('button', { name: 'Trust the new certificate' }));

  const sent = calls.filter(
    (call) => call.method === 'POST' && call.path === 'devices/gate/certificate',
  );
  expect(sent.at(-1)?.body).toBe(JSON.stringify({ sha256: THIRD.sha256 }));
});

test('under require-trusted the panel offers no trust of the new certificate', async () => {
  const box = createMockControlPlane();
  box.changeDeviceCertificate('gate');
  const { client } = recorder(box);
  const own = await client.getCameraSettings('gate');
  await client.updateCameraSettings('gate', {
    values: { 'cameras.tls_trust': 'require_trusted' },
    revision: own.revision,
  });
  const { panel } = await openGate(box);

  expect(await within(panel).findByText(CERTIFICATE_CHANGED_REQUIRE_TRUSTED)).toBeVisible();
  expect(panel).toHaveTextContent('accepts only certificates the server already trusts');
  expect(within(panel).queryByText(CERTIFICATE_CHANGED)).not.toBeInTheDocument();
  expect(
    within(panel).queryByRole('button', { name: 'Trust the new certificate' }),
  ).not.toBeInTheDocument();
});

test('a re-trust the server refuses for require-trusted says what can be changed', async () => {
  const box = createMockControlPlane();
  box.changeDeviceCertificate('gate');
  const { user, panel } = await openGate(box);
  const button = await within(panel).findByRole('button', { name: 'Trust the new certificate' });
  // Set elsewhere after the panel read the camera's settings.
  const { client } = recorder(box);
  const own = await client.getCameraSettings('gate');
  await client.updateCameraSettings('gate', {
    values: { 'cameras.tls_trust': 'require_trusted' },
    revision: own.revision,
  });
  await user.click(button);
  const dialog = screen.getByRole('dialog', { name: 'Trust the new certificate?' });
  await user.click(within(dialog).getByRole('button', { name: 'Trust the new certificate' }));

  const refusal = await within(dialog).findByRole('alert');
  expect(refusal).toHaveTextContent('This camera needs a certificate the server trusts');
  expect(refusal).toHaveTextContent('Trust on first use');
  expect(dialog).toBeInTheDocument();
});

// ---------- Settings › Cameras ----------

function SettingsRouted() {
  const hash = useSyncExternalStore(
    (onChange) => {
      window.addEventListener('hashchange', onChange);
      return () => {
        window.removeEventListener('hashchange', onChange);
      };
    },
    () => window.location.hash,
  );
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

function renderCamerasSettings(box = createMockControlPlane()) {
  act(() => {
    window.location.hash = '#/settings/cameras';
  });
  const { calls, client } = recorder(box);
  render(
    <ApiContext value={client}>
      <SettingsRouted />
    </ApiContext>,
  );
  return { calls };
}

test('Settings › Cameras has the Finding cameras and Certificates cards, saved as one form', async () => {
  const user = userEvent.setup();
  const { calls } = renderCamerasSettings();
  const form = await screen.findByRole('form', { name: 'Cameras' });

  const multicast = within(form).getByRole('switch', { name: 'Multicast discovery' });
  const scan = within(form).getByRole('switch', { name: 'Whole network scan' });
  expect(multicast).toBeChecked();
  expect(scan).not.toBeChecked();
  expect(within(form).getByLabelText('Network to scan')).toHaveValue('');
  expect(within(form).getByRole('radio', { name: 'Trust on first use' })).toBeChecked();
  // No "accept any certificate".
  // Two for the certificates, the PTZ card's Joystick and Buttons (its move mode is per camera only)
  // and Autotrack's three aim points (Head and body, Box centre, Box edges).
  expect(within(form).getAllByRole('radio')).toHaveLength(7);
  expect(
    within(form).getByRole('radio', { name: 'Require a trusted certificate' }),
  ).toBeInTheDocument();

  await user.click(multicast);
  await user.click(scan);
  await user.type(within(form).getByLabelText('Network to scan'), '192.168.4.0/22');
  await user.click(within(form).getByRole('radio', { name: 'Require a trusted certificate' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(await screen.findByText('Settings saved')).toBeInTheDocument();
  const patch = calls.find((call) => call.method === 'PATCH' && call.path === 'settings');
  expect(JSON.parse(patch?.body ?? '{}')).toMatchObject({
    values: {
      'discovery.multicast': false,
      'discovery.network_scan': true,
      'discovery.network_scan_range': '192.168.4.0/22',
      'cameras.tls_trust': 'require_trusted',
    },
  });
});

test('a scan range that is not private or wider than a /16 is refused at its field', async () => {
  const user = userEvent.setup();
  renderCamerasSettings();
  const form = await screen.findByRole('form', { name: 'Cameras' });
  const range = within(form).getByLabelText('Network to scan');

  await user.type(range, '8.8.0.0/16');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(range).toHaveAttribute('aria-invalid', 'true');
  });
});

test("a camera's Settings tab overrides certificate trust for that camera alone", async () => {
  const user = userEvent.setup();
  const { calls } = renderCamerasSettings();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: 'Gate settings' });
  await user.click(within(form).getByRole('button', { name: 'Advanced' }));

  await user.click(within(form).getByRole('radio', { name: 'Require a trusted certificate' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(
      calls.find((call) => call.method === 'PATCH' && call.path === 'devices/gate/settings')?.body,
    ).toBe('{"values":{"cameras.tls_trust":"require_trusted"},"revision":1}');
  });
  expect(calls.some((call) => call.method === 'PATCH' && call.path === 'settings')).toBe(false);
});
