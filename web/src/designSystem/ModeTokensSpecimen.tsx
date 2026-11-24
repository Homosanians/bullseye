import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { ModeToken } from '../api/types';
import { Button } from '../components/Button';
import { SettingGroup } from '../components/SettingRow';
import { Table, type TableColumn } from '../components/Table';
import { ModeTokensCard } from '../screens/settings/ModeTokensCard';
import { DoDont } from './DoDont';

/*
 * Home and Away (modes plan, Task 6) on the design-system page: Settings › Modes' Switch from Home
 * Assistant card, drawn from a made-up token with no server. The secret is never in a list.
 */

const DS_TOKENS: ModeToken[] = [
  {
    id: 'ds-token',
    name: 'Home Assistant',
    createdBy: 'Anna',
    created: '2026-11-20T10:00:00Z',
    lastUsed: '2026-11-23T18:00:00Z',
  },
];

/** A box with one mode token; a new one and a revoke are kept for the page's life. */
const DS_TOKENS_API = {
  listModeTokens: () => Promise.resolve([...DS_TOKENS]),
  createModeToken: (name: string) =>
    Promise.resolve({
      token: {
        id: `ds-${name}`,
        name,
        createdBy: 'Anna',
        created: new Date().toISOString(),
        lastUsed: null,
      },
      secret: 'q9Zx3lV0w2Rk7bTn4sYc1uHm8dJf6aPe5gLo-_QiWvE',
    }),
  revokeModeToken: () => Promise.resolve(),
} as unknown as ApiClient;

interface ShownAgain {
  name: string;
  secret: string;
}

const BAD_COLUMNS: TableColumn<ShownAgain>[] = [
  { key: 'name', header: 'Name', render: (row) => row.name },
  { key: 'secret', header: 'Token', render: (row) => <code>{row.secret}</code> },
  {
    key: 'show',
    header: 'Show',
    hideHeader: true,
    render: () => <Button variant="link">Copy</Button>,
  },
];

/** Settings › Modes: Switch from Home Assistant, a table of tokens with Revoke, and New token. */
export function ModeTokensSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <ApiContext value={DS_TOKENS_API}>
            <ModeTokensCard origin="https://bullseye.local" />
          </ApiContext>
        ),
        why: 'the name with when it was made, Last used, Revoke asking first, and New token: the secret is shown once in the dialog that makes it, with Copy and the addresses, and never again.',
      }}
      bad={{
        example: (
          <SettingGroup title="Switch from Home Assistant">
            <Table
              label="Tokens"
              columns={BAD_COLUMNS}
              rows={[{ name: 'Home Assistant', secret: 'q9Zx3lV0w2Rk7bTn4s…' }]}
              rowKey={(row) => row.name}
            />
          </SettingGroup>
        ),
        why: 'the secret shown again in the list: anyone who opens Settings can copy it, and Bullseye would have to keep it, not only its hash.',
      }}
    />
  );
}
