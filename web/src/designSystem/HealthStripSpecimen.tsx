import { useMemo } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { KeyValueList } from '../components/SidePanel';
import { HealthStrip } from '../screens/devices/HealthStrip';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * The camera's health strip on the design-system page (recording health, 2026-11-23): drawn by its
 * real component on the mock box (every state once a day), then the availability rule beside its
 * counter-example.
 */

const NOW = Date.now();

export function HealthStripSpecimen() {
  const api = useMemo(() => createApiClient({ fetch: createMockControlPlane(NOW).fetch }), []);
  return (
    <div className={styles.stack}>
      <div className={styles.panel}>
        <ApiContext value={api}>
          <HealthStrip cameraId="gate" />
        </ApiContext>
      </div>
      <DoDont
        good={{
          example: (
            <div className={styles.panel}>
              <KeyValueList
                items={[
                  {
                    key: 'availability',
                    label: 'Availability',
                    value: '96.9%',
                    detail:
                      'Judged by the current recording setting, from when the camera was added or its oldest footage kept',
                  },
                  { key: 'lost', label: 'Footage lost', value: '45 minutes' },
                ]}
              />
            </div>
          ),
          why: 'The strip is one bar of spans after the pressure strip; availability says how it is judged, on its muted line; spans too narrow to show fold into one.',
        }}
        bad={{
          example: (
            <div className={styles.panel}>
              <KeyValueList
                items={[
                  { key: 'availability', label: 'Availability', value: '96.9% · 45 min lost' },
                ]}
              />
            </div>
          ),
          why: 'A TimeChart for the strip; availability without saying how it is judged; a tab stop for every short drop; figures joined by a middle dot.',
        }}
      />
    </div>
  );
}
