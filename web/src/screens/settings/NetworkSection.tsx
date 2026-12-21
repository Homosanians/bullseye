import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import type { NetworkCheck, NetworkFacts } from '../../api/types';
import { StatusText } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import buttonStyles from '../../components/Button.module.css';
import { cx } from '../../components/cx';
import inputStyles from '../../components/TextInput.module.css';
import { CertificateFacts } from '../CertificateFacts';
import {
  SettingGroup,
  SettingNote,
  SettingRow,
  SettingSubheading,
} from '../../components/SettingRow';
import { caption, choiceText, current } from './fields';
import {
  BASE_PATH_INFO,
  CERT_ADDRESSES_INFO,
  HOSTNAMES_INFO,
  HOST_NAME_INFO,
  HTTP_PORT_INFO,
  HTTPS_PORT_INFO,
  PHONE_CERTIFICATE_INFO,
  PLAIN_HTTP_INFO,
  PROXY_INFO,
  PUBLIC_ADDRESS_INFO,
  TRUSTED_PROXIES_INFO,
} from './networkText';
import { SectionForm } from './SectionForm';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

interface ScopeProps {
  scope: SettingsScope;
}

const PUBLIC_PATH = 'network.public_url';

/** The facts, loaded once; `retry` asks again after a failure. */
function useNetworkFacts() {
  const api = useApi();
  const [facts, setFacts] = useState<NetworkFacts | null>(null);
  const [failed, setFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let live = true;
    api.getNetwork().then(
      (answer) => {
        if (live) {
          setFacts(answer);
          setFailed(false);
        }
      },
      () => {
        if (live) setFailed(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, attempt]);
  const retry = useCallback(() => {
    setFailed(false);
    setAttempt((count) => count + 1);
  }, []);
  return { facts, failed, retry };
}

const list = (items: readonly string[], none: string) =>
  items.length > 0 ? items.join(', ') : none;

function Fact({ label, info, children }: { label: string; info?: string; children: string }) {
  return (
    <SettingRow label={label} info={info} labelFor="group">
      <span className={styles.fact}>{children}</span>
    </SettingRow>
  );
}

function InterfaceTable({ interfaces }: { interfaces: NetworkFacts['interfaces'] }) {
  return (
    <table aria-label="Network interfaces" className={styles.interfaces}>
      <thead>
        <tr>
          <th scope="col">Name</th>
          <th scope="col">Status</th>
          <th scope="col">MAC</th>
          <th scope="col">Addresses</th>
        </tr>
      </thead>
      <tbody>
        {interfaces.map((adapter) => (
          <tr key={adapter.name}>
            <th scope="row">{adapter.name}</th>
            <td>{adapter.up ? 'Up' : 'Down'}</td>
            <td>{adapter.mac ?? '–'}</td>
            <td>{list(adapter.addresses, '–')}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/**
 * The server's local CA, which a phone installs to trust the server (push needs it): a Download
 * link and the fingerprint to compare on the phone. The user's own certificate, or a proxy's,
 * needs nothing installed from here.
 */
function PhoneCertificate({ facts }: { facts: NetworkFacts }) {
  const api = useApi();
  if (facts.certificate === 'own') {
    return <span className={styles.fact}>Your own certificate is in use</span>;
  }
  if (facts.certificate === 'proxy') {
    return <span className={styles.fact}>Your reverse proxy’s certificate is in use</span>;
  }
  if (facts.localCa === null) {
    return <span className={styles.fact}>Made when the server first serves HTTPS</span>;
  }
  return (
    <div className={styles.phoneCertificate}>
      <a
        className={cx(buttonStyles.button, buttonStyles.link, styles.touchLink)}
        href={api.localCaUrl()}
      >
        Download
      </a>
      <CertificateFacts certificate={facts.localCa} />
    </div>
  );
}

/**
 * Network › This box, and How it is reached: read-only, each start setting naming its .env variable.
 * The rows are there before the facts come, with "…" for a value, so the page does not jump.
 */
export function NetworkFactsView({
  facts,
  failed,
  retry,
}: {
  facts: NetworkFacts | null;
  failed: boolean;
  retry: () => void;
}) {
  const { t } = useTranslation('core');
  const wait = '…';
  return (
    <>
      {failed && (
        <div role="alert" className={styles.notice}>
          <p>The network facts could not be read.</p>
          <div className={styles.noticeActions}>
            <Button variant="primary" onClick={retry}>
              Try again
            </Button>
          </div>
        </div>
      )}
      <SettingGroup title="This server">
        <Fact label="Host name" info={HOST_NAME_INFO}>
          {facts ? facts.hostname : wait}
        </Fact>
        <Fact label="Container">{facts ? (facts.inContainer ? 'Yes' : 'No') : wait}</Fact>
        <Fact label="Gateway">{facts ? list(facts.gateways, 'None found') : wait}</Fact>
        <Fact label="DNS servers">{facts ? list(facts.dnsServers, 'None found') : wait}</Fact>
        <SettingSubheading>Network interfaces</SettingSubheading>
        <div className={styles.interfacesWrap}>
          <InterfaceTable interfaces={facts?.interfaces ?? []} />
        </div>
      </SettingGroup>
      <SettingGroup title="How it is reached">
        <Fact label="HTTPS port" info={HTTPS_PORT_INFO}>
          {facts
            ? facts.httpsPort === null
              ? 'Not used behind a proxy'
              : String(facts.httpsPort)
            : wait}
        </Fact>
        <Fact label="HTTP port" info={HTTP_PORT_INFO}>
          {facts ? (facts.httpPort === null ? 'Not served' : String(facts.httpPort)) : wait}
        </Fact>
        <Fact label={t('networkFacts.plainHttp')} info={PLAIN_HTTP_INFO}>
          {facts
            ? facts.plainHttp
              ? t('networkFacts.plainHttpOn')
              : t('networkFacts.plainHttpOff')
            : wait}
        </Fact>
        <Fact label="Proxy mode" info={PROXY_INFO}>
          {facts ? (facts.proxyMode ? 'On' : 'Off') : wait}
        </Fact>
        <Fact label="Base path" info={BASE_PATH_INFO}>
          {facts
            ? facts.basePath === '' || facts.basePath === '/'
              ? 'None'
              : facts.basePath
            : wait}
        </Fact>
        <Fact label="Trusted proxies" info={TRUSTED_PROXIES_INFO}>
          {facts ? list(facts.trustedProxies, 'None') : wait}
        </Fact>
        <Fact label="Host names" info={HOSTNAMES_INFO}>
          {facts ? list(facts.hostnames, 'None listed') : wait}
        </Fact>
        <Fact label="Certificate addresses" info={CERT_ADDRESSES_INFO}>
          {facts ? list(facts.certificateAddresses, 'None listed') : wait}
        </Fact>
        <SettingRow
          label="Certificate for phones"
          info={PHONE_CERTIFICATE_INFO}
          labelFor="group"
          kind="block"
        >
          {facts ? <PhoneCertificate facts={facts} /> : <span className={styles.fact}>{wait}</span>}
        </SettingRow>
      </SettingGroup>
    </>
  );
}

/** The card of the search results: the facts load themselves. */
export function NetworkFactsCard() {
  return <NetworkFactsView {...useNetworkFacts()} />;
}

/** Network › Public address: the one setting this page changes. */
export function PublicAddressCard({ scope }: ScopeProps) {
  const stored = scope.stored(PUBLIC_PATH);
  if (!stored) return null;
  const label = 'Public address';
  const value = choiceText(current(scope, PUBLIC_PATH));
  return (
    <SettingGroup title="Public address">
      <SettingRow
        label={label}
        info={PUBLIC_ADDRESS_INFO}
        path={PUBLIC_PATH}
        error={scope.errors[PUBLIC_PATH]}
        {...caption(scope, 'global', PUBLIC_PATH, label, (saved) =>
          choiceText(saved) === '' ? 'not set' : choiceText(saved),
        )}
      >
        {(ids) => (
          <div
            className={`${inputStyles.input} ${ids.invalid ? inputStyles.invalid : ''} ${styles.select}`}
          >
            <input
              id={ids.controlId}
              name="network-public-url"
              type="url"
              inputMode="url"
              autoComplete="off"
              spellCheck={false}
              autoCapitalize="off"
              placeholder="https://bullseye.example.com"
              aria-invalid={ids.invalid ? true : undefined}
              aria-describedby={ids.describedBy}
              value={value}
              onChange={(event) => {
                const text = event.target.value;
                const trimmed = text.trim();
                scope.setDraft(
                  PUBLIC_PATH,
                  trimmed === ''
                    ? { text, wire: null, complete: true, inherit: true }
                    : { text, wire: trimmed, complete: true },
                );
              }}
            />
          </div>
        )}
      </SettingRow>
    </SettingGroup>
  );
}

const TARGETS: Readonly<Record<string, string>> = {
  pushGoogle: 'Push service: Google',
  pushMozilla: 'Push service: Mozilla',
  pushApple: 'Push service: Apple',
  pushMicrosoft: 'Push service: Microsoft',
  mailServer: 'Mail server',
};

/** Network › Connectivity: asks the box to reach the push services and the mail server. */
export function ConnectivityCard() {
  const api = useApi();
  const [checks, setChecks] = useState<NetworkCheck[] | null>(null);
  const [running, setRunning] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  function run() {
    setRunning(true);
    setFailure(null);
    api.checkNetwork().then(
      (answer) => {
        if (!mounted.current) return;
        setChecks(answer);
        setRunning(false);
      },
      (error: unknown) => {
        if (!mounted.current) return;
        setFailure(
          error instanceof ApiError && error.status === 403
            ? 'Only an administrator can check the connections.'
            : 'The check could not be run.',
        );
        setRunning(false);
      },
    );
  }

  return (
    <SettingGroup
      title="Connectivity"
      info="Whether this server reaches the services that deliver push notifications, and your mail server. Each is given 5 seconds."
      action={
        <Button variant="link" className={styles.touchLink} waiting={running} onClick={run}>
          Check connections
        </Button>
      }
    >
      {failure && (
        <div role="alert" className={styles.notice}>
          <p>{failure}</p>
        </div>
      )}
      {checks && (
        <ul aria-label="Connection results" className={styles.checks}>
          {checks.map((check) => (
            <li key={check.target}>
              <span>{TARGETS[check.target] ?? check.target}</span>
              <StatusText tone={check.ok ? 'success' : 'danger'}>
                {check.ok ? 'Reachable' : 'Not reachable'}
              </StatusText>
              <SettingNote>{check.detail}</SettingNote>
            </li>
          ))}
          {!checks.some((check) => check.target === 'mailServer') && (
            <li>
              <span>{TARGETS.mailServer}</span>
              <StatusText tone="muted">Not configured</StatusText>
            </li>
          )}
        </ul>
      )}
    </SettingGroup>
  );
}

/** Settings › Network: the network as the box sees it, the public address, and a connectivity check. */
export function NetworkSection({ scope }: ScopeProps) {
  const state = useNetworkFacts();
  return (
    <>
      <SectionForm scope={scope} name="Network">
        <NetworkFactsView {...state} />
        <PublicAddressCard scope={scope} />
      </SectionForm>
      <ConnectivityCard />
    </>
  );
}
