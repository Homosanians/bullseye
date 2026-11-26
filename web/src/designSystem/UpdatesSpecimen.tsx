import { useMemo } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { seedUpdates } from '../api/mockUpdates';
import { Button } from '../components/Button';
import { Callout } from '../components/Callout';
import { KeyValueList } from '../components/SidePanel';
import { UpdateNotice } from '../components/UpdateNotice';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * Updates on the design-system page (release plumbing Task 9; patterns/system.md, Updates): the
 * shell's notice drawn by its real component, wide and on a phone, then the Updates card's rules
 * beside their counter-examples.
 */

const at = (offsetMs: number) => new Date(Date.now() + offsetMs).toISOString();
const AVAILABLE = seedUpdates('available', at);
const FAILED = seedUpdates('failed', at);

export function UpdatesSpecimen() {
  const api = useMemo(() => createApiClient({ fetch: createMockControlPlane().fetch }), []);
  return (
    <ApiContext value={api}>
      <div className={styles.stack}>
        <span className={styles.caption}>
          The shell's strip, to an admin (from 600 px, then a phone)
        </span>
        <UpdateNotice placement="inline" phone={false} updates={AVAILABLE} />
        <UpdateNotice placement="inline" phone updates={AVAILABLE} />
        <UpdateNotice placement="inline" phone={false} updates={FAILED} />
        <DoDont
          good={{
            example: (
              <div className={styles.panel}>
                <KeyValueList
                  items={[
                    { key: 'running', label: 'Running', value: '0.1.0+3f9c2ab' },
                    {
                      key: 'check',
                      label: 'Last check',
                      value: '2 hours ago',
                      detail: "Couldn't check for updates",
                    },
                    {
                      key: 'newest',
                      label: 'Newest release',
                      value: (
                        <>
                          0.2.0{' '}
                          <a href="https://github.com/" target="_blank" rel="noreferrer">
                            Release notes
                          </a>
                        </>
                      ),
                    },
                  ]}
                />
                <Callout tone="warning">
                  The update to 0.2.0 was undone, and 0.1.0 is back. The backup made before the
                  update is kept. Camera Gate did not record again within 300 seconds.
                </Callout>
                <div>
                  <Button variant="primary" busy disabled>
                    Update now
                  </Button>
                </div>
              </div>
            ),
            why: 'Facts in a KeyValueList, a failed check its muted second line; how the update ended in one Callout with its reason; the wait is on the busy button. The newer release is in the one strip under the top bar, for admins only.',
          }}
          bad={{
            example: (
              <div className={styles.panel}>
                <KeyValueList
                  items={[
                    {
                      key: 'check',
                      label: 'Last check',
                      value: "2 hours ago: Couldn't check for updates",
                    },
                  ]}
                />
                <p className={styles.caption}>Updating, backing up the box (step 6 of 9)…</p>
                <div>
                  <Button variant="primary">Update now</Button>
                </div>
              </div>
            ),
            why: 'A reason joined to the time with a colon; status words beside an idle button; "the box"; a second banner under the connection strip, or the notice shown to someone who is not an admin.',
          }}
        />
        <span className={styles.caption}>
          Automatic updates (Task 10): the switch under Check for updates, and the last attempt
        </span>
        <DoDont
          good={{
            example: (
              <div className={styles.panel}>
                <KeyValueList
                  items={[
                    {
                      key: 'auto',
                      label: 'Last automatic update',
                      value: 'Rolled back from 0.2.0',
                      detail: 'Yesterday at 03:12',
                    },
                  ]}
                />
                <Callout tone="warning">
                  Automatic update. The update to 0.2.0 was undone, and 0.1.0 is back. The backup
                  made before the update is kept.
                </Callout>
                <p className={styles.caption}>
                  Automatic updates: Off | Notify | Install, Install disabled, the row&apos;s note
                  &quot;Install needs the updater, which is not running.&quot;
                </p>
              </div>
            ),
            why: 'The last automatic attempt is one more row of the KeyValueList, its time the muted second line; an outcome the schedule asked for opens its Callout with "Automatic update."; without the updater the Install segment of the ChoiceSetting is disabled, the row’s own note saying why.',
          }}
          bad={{
            example: (
              <div className={styles.panel}>
                <KeyValueList
                  items={[{ key: 'auto', label: 'Automatic', value: 'Rolled back · yesterday' }]}
                />
                <Callout tone="info">Automatic updates are unavailable.</Callout>
                <p className={styles.caption}>Scheduled for 03:00…</p>
              </div>
            ),
            why: 'A middle dot joining the outcome and its time; a Callout in place of the row’s own note; status words ("Scheduled for 03:00…", "Waiting 2 more days") beside the choice; an outcome that does not say it was automatic.',
          }}
        />
      </div>
    </ApiContext>
  );
}
