import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { AccessToken } from '../api/types';
import { AddToListDialog } from '../components/AddToListDialog';
import { SubscriptionForm } from '../filters/SubscriptionForm';
import { NameDialog } from '../modules/faces/parts';
import { AREAS } from './areas';
import { AsAdmin } from '../test/asAdmin';
import { Cases } from './Cases';
import { AddToCaseDialog } from './cases/AddToCaseDialog';
import { ChangePasswordDialog } from './ChangePassword';
import { ExtendDialog } from './settings/api/ExtendDialog';
import { TokenForm } from './settings/api/TokenForm';
import { NEW_DRAFT } from './settings/api/tokenDraft';

/*
 * A form that closes once its save is answered takes nothing while it is on its way: what was typed
 * meanwhile would go with it, without a word. Cancel stays. The lint rule finds the forms that are
 * not written so; these are some of them as a person meets them.
 */

const never = () => new Promise<never>(() => undefined);
const nothing = () => undefined;
const casesArea = AREAS.find((area) => area.id === 'cases');
const CasesPage = () => casesArea && <Cases area={casesArea} path="" />;
const NOW = Date.now();

const TOKEN: AccessToken = {
  ...({ id: 't', name: 'Dashboard', rights: ['read'], cameras: null } as AccessToken),
  created: new Date(NOW).toISOString(),
  expires: null,
};

interface Form {
  name: string;
  ui: ReactNode;
  /** What is done before the press: the fields a save needs. */
  fill?: (user: ReturnType<typeof userEvent.setup>) => Promise<void>;
  press: string;
  /** The write that is never answered. */
  slow?: keyof ApiClient;
}

const FORMS: Form[] = [
  {
    name: 'a new access token',
    ui: (
      <TokenForm
        begin={{ ...NEW_DRAFT, name: 'Dashboard' }}
        replaces={null}
        linked={false}
        now={NOW}
        devices={[]}
        devicesFailure={null}
        onReadDevices={nothing}
        onClose={nothing}
        onAsked={nothing}
        onMade={nothing}
        onFailed={nothing}
      />
    ),
    press: 'Create',
    slow: 'createAccessToken',
  },
  {
    name: 'an access token made to last longer',
    ui: <ExtendDialog token={TOKEN} now={NOW} onClose={nothing} onExtended={nothing} />,
    press: 'Extend',
    slow: 'extendAccessToken',
  },
  {
    name: 'a new case',
    ui: <CasesPage />,
    fill: async (user) => {
      await user.click(await screen.findByRole('button', { name: 'New case' }));
      await user.type(screen.getByLabelText('Title'), 'Broken gate');
    },
    press: 'Create case',
    slow: 'createCase',
  },
  {
    name: 'a clip added to a case',
    ui: (
      <AddToCaseDialog
        cameraId="gate"
        cameraName="Gate"
        playheadMs={NOW}
        stream="main"
        onClose={nothing}
        onAdded={nothing}
      />
    ),
    press: 'Add',
    slow: 'addClip',
  },
  {
    name: 'something put on a list',
    ui: (
      <AddToListDialog
        subject="AB 123"
        lists={[{ id: 'staff', name: 'Staff' }]}
        onCreateList={never}
        onAdd={never}
        onClose={nothing}
      />
    ),
    press: 'Add',
  },
  {
    name: 'a name',
    ui: (
      <NameDialog
        title="Name them"
        initial="Person A"
        action="Save"
        suggestions={['Person B']}
        onSave={never}
        onClose={nothing}
      />
    ),
    press: 'Save',
  },
  {
    name: 'my own password',
    ui: (
      <ChangePasswordDialog
        onDone={nothing}
        onClose={nothing}
        ownPassword={{
          late: null,
          forget: nothing,
          formOpened: () => nothing,
          send: () => nothing,
        }}
      />
    ),
    fill: async (user) => {
      await user.type(screen.getByLabelText('Current password'), 'old-example');
      await user.type(screen.getByLabelText('New password'), 'new-example');
      await user.type(screen.getByLabelText('New password again'), 'new-example');
    },
    press: 'Change password',
    slow: 'changePassword',
  },
  {
    name: 'a subscription',
    ui: <SubscriptionForm value={null} onSave={never} onCancel={nothing} />,
    press: 'Notify me',
  },
];

const controls = (within_: HTMLElement) =>
  [
    ...within_.querySelectorAll<HTMLElement>('input, textarea, [role="combobox"], [role="switch"]'),
  ].filter((one) => one.getAttribute('type') !== 'file' && one.getAttribute('type') !== 'hidden');

test.each(FORMS)('$name takes nothing while it is being saved', async (form) => {
  const api = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  const user = userEvent.setup();
  const { container } = render(
    <ApiContext value={form.slow === undefined ? api : { ...api, [form.slow]: never }}>
      <AsAdmin>{form.ui}</AsAdmin>
    </ApiContext>,
  );
  await form.fill?.(user);
  const where = screen.queryByRole('dialog') ?? container;
  const save = await within(where).findByRole('button', { name: form.press });
  await waitFor(() => {
    expect(save).toBeEnabled();
  });
  const fields = controls(where);
  expect(fields).not.toHaveLength(0);
  await user.click(save);
  for (const field of fields) expect(field).toBeDisabled();
  expect(within(where).getByRole('button', { name: 'Cancel' })).toBeEnabled();
});
