import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { AccessToken } from '../api/types';
import { Button } from '../components/Button';
import { SettingGroup } from '../components/SettingRow';
import { Table, type TableColumn } from '../components/Table';
import { ApiSection } from '../screens/settings/ApiSection';
import styles from './ApiTokensSpecimen.module.css';
import { DoDont } from './DoDont';

/*
 * Settings › API on the design-system page: its access tokens, made up and with no server. A key is never in a list.
 */

const DAY_MS = 86_400_000;
const at = (days: number) => new Date(Date.now() + days * DAY_MS).toISOString();

const TOKENS: AccessToken[] = [
  {
    id: 'ds-automation',
    name: 'Home automation',
    rights: ['read', 'see_mode', 'switch_mode'],
    cameras: null,
    createdBy: 'Person A',
    createdById: 'person-a',
    makerActive: true,
    created: at(-20),
    expires: at(345),
    lastUsed: at(0),
    replacedBy: null,
    refused: null,
  },
  {
    id: 'ds-opener',
    name: 'Gate opener',
    rights: ['read', 'images', 'names'],
    cameras: ['gate'],
    createdBy: 'Person A',
    createdById: 'person-a',
    makerActive: true,
    created: at(-356),
    expires: at(9),
    lastUsed: at(0),
    replacedBy: null,
    refused: null,
  },
];

const TOKENS_API = {
  listAccessTokens: () => Promise.resolve(TOKENS),
  accessTokensOpenApiUrl: () => '#api-tokens',
} as unknown as ApiClient;

interface ShownAgain {
  name: string;
  key: string;
}

const BAD_COLUMNS: TableColumn<ShownAgain>[] = [
  { key: 'name', header: 'Name', render: (row) => row.name },
  { key: 'key', header: 'Token', render: (row) => <code>{row.key}</code> },
  {
    key: 'copy',
    header: 'Copy',
    hideHeader: true,
    render: () => <Button variant="link">Copy</Button>,
  },
];

/** Settings › API: the tokens as they are listed, and a list that would show the keys again. */
export function ApiTokensSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <ApiContext value={TOKENS_API}>
            {/* A picture of the list: its buttons would need a server. */}
            <div className={styles.cards} inert>
              <ApiSection
                query=""
                devices={[]}
                devicesFailure={null}
                onDevicesStale={() => undefined}
                onDocked={() => undefined}
                onKeyHeld={() => undefined}
                address="https://bullseye.local/api/integration/v1"
              />
            </div>
          </ApiContext>
        ),
        why: 'what each token may do and until when, at a glance; the rest is in its panel, one press away. The key was shown once, in the dialog that made it.',
      }}
      bad={{
        example: (
          <SettingGroup title="Access tokens">
            <Table
              label="Tokens"
              columns={BAD_COLUMNS}
              rows={[{ name: 'Gate opener', key: 'bse_…' }]}
              rowKey={(row) => row.name}
            />
          </SettingGroup>
        ),
        why: 'the key shown again in the list: anyone who opens Settings can copy it, and Bullseye would have to keep it, not only what it needs to know it again.',
      }}
    />
  );
}
