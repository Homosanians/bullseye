import { useState } from 'react';
import type { Device } from '../../api/types';
import { Button } from '../../components/Button';
import { Modal, ModalActions } from '../../components/Modal';
import { PtzSelfTestDialog } from './PtzSelfTest';
import styles from './ptz.module.css';

/**
 * The last, optional step of adding a camera that reports PTZ: test it now. The camera is already added (the
 * self-test is a device action), so leaving at any point only closes the window. Skip is the default.
 */
export function PtzAdoptStep({ device, onDone }: { device: Device; onDone: () => void }) {
  const [asking, setAsking] = useState(true);
  if (!asking) {
    return <PtzSelfTestDialog deviceId={device.id} onClose={onDone} onDone={() => undefined} />;
  }
  return (
    <Modal title="Test PTZ" onClose={onDone}>
      <p className={styles.ptzConsent}>
        {device.name} can pan, tilt or zoom. Bullseye can test what it really does, so that only
        what works is offered: moving, going to a position, saving presets and going home. You can
        do this later in the camera’s settings.
      </p>
      <ModalActions>
        <Button block onClick={onDone}>
          Skip
        </Button>
        <Button
          block
          variant="primary"
          onClick={() => {
            setAsking(false);
          }}
        >
          Test PTZ…
        </Button>
      </ModalActions>
    </Modal>
  );
}
