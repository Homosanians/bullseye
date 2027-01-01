import { Plus } from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { Vehicle } from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Card } from '../../components/Card';
import { ChipInput } from '../../components/ChipInput';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { SavingFields } from '../../components/SavingFields';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { TextInput } from '../../components/TextInput';
import { KIND_ICONS } from '../../events/EventGlyph';
import { NamedFilterAction } from '../../filters/NamedFilterAction';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { fieldRefusal, reasonOf } from './refusals';
import { usePlatesAccess } from './access';
import styles from './plates.module.css';

/**
 * A known vehicle made or changed: its name and its plates, all of them (a plate left out is taken
 * off it). Save is busy while the box answers and the dialog closes on success; a refused field is
 * said under it, any other refusal marked on the button (README rule 23).
 */
function VehicleDialog({
  vehicle,
  onSaved,
  onClose,
}: {
  vehicle: Vehicle | null;
  onSaved: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [name, setName] = useState(vehicle?.name ?? '');
  const [texts, setTexts] = useState<string[]>(vehicle ? [...vehicle.texts] : []);
  const [errors, setErrors] = useState<{ name?: string; texts?: string }>({});
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();
  const title = vehicle ? t('plates.editNamed', { name: vehicle.name }) : t('plates.newVehicle');
  const action = vehicle ? t('plates.save') : t('plates.create');

  async function save() {
    if (busy) return;
    const found: { name?: string; texts?: string } = {};
    if (name.trim() === '') found.name = t('plates.nameIt');
    if (texts.length === 0) found.texts = t('plates.plateIt');
    setErrors(found);
    if (Object.keys(found).length > 0) return;
    failures.succeed('save');
    setBusy(true);
    try {
      const request = { name: name.trim(), texts };
      if (vehicle) await api.saveVehicle(vehicle.id, request);
      else await api.createVehicle(request);
      onSaved();
    } catch (refused) {
      setBusy(false);
      const named = fieldRefusal(refused, 'name');
      const plated = fieldRefusal(refused, 'texts');
      if (named !== null || plated !== null) {
        setErrors({
          ...(named === null ? {} : { name: named }),
          ...(plated === null ? {} : { texts: plated }),
        });
      } else {
        failures.fail('save', action, reasonOf(refused));
      }
    }
  }

  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          void save();
        }}
      >
        <SavingFields busy={busy}>
          <TextInput
            label={t('plates.name')}
            value={name}
            maxLength={64}
            placeholder={t('plates.vehicleNameHint')}
            error={errors.name}
            onChange={(event) => {
              setName(event.target.value);
            }}
          />
          <ChipInput
            label={t('plates.plates')}
            values={texts}
            placeholder={t('plates.plateHint')}
            {...(errors.texts === undefined ? {} : { error: errors.texts })}
            onChange={setTexts}
          />
        </SavingFields>
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('plates.cancel')}
          </Button>
          <Button
            block
            variant="primary"
            type="submit"
            busy={busy}
            saveFailure={failures.of('save')}
          >
            {action}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

/**
 * The Vehicles tab (who views plates reads it, who manages them changes it): each known vehicle
 * with its name, its plates and the lists it is on; made, changed and deleted here (a delete asks
 * first, and is audited by the box).
 */
export function PlateVehicles() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = usePlatesAccess();
  const [vehicles, setVehicles] = useState<Vehicle[] | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [editing, setEditing] = useState<Vehicle | 'new' | null>(null);
  const [round, setRound] = useState(0);
  const failures = useSaveFailures();
  const changed = useCallback(() => {
    setRound((was) => was + 1);
  }, []);

  useEffect(() => {
    let alive = true;
    api.listVehicles().then(
      (found) => {
        if (!alive) return;
        setVehicles(found);
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure(reasonOf(error));
      },
    );
    return () => {
      alive = false;
    };
  }, [api, round]);

  return (
    <>
      {canManage && (
        <div className={styles.head}>
          <Button
            variant="primary"
            onClick={() => {
              setEditing('new');
            }}
          >
            <Icon icon={Plus} size="sm" /> {t('plates.newVehicle')}
          </Button>
        </div>
      )}
      {failure !== null && <ErrorAlert>{failure}</ErrorAlert>}
      {vehicles === null && failure === null && (
        <SkeletonGroup label={t('plates.vehiclesTab')}>
          <Skeleton shape="block" height={96} />
        </SkeletonGroup>
      )}
      {vehicles !== null &&
        (vehicles.length === 0 ? (
          <EmptyState icon={KIND_ICONS.vehicle}>{t('plates.noVehicles')}</EmptyState>
        ) : (
          <div className={styles.cards}>
            {vehicles.map((vehicle) => (
              <Card
                key={vehicle.id}
                title={vehicle.name}
                action={
                  canManage && (
                    <ActionLinks label={vehicle.name} className={styles.headLinks}>
                      <Button
                        variant="link"
                        onClick={() => {
                          setEditing(vehicle);
                        }}
                      >
                        {t('plates.edit')}
                      </Button>
                      <ConfirmAction
                        label={t('plates.delete')}
                        title={t('plates.deleteNamed', { name: vehicle.name })}
                        confirmLabel={t('plates.delete')}
                        destructive
                        saveFailure={failures.of(vehicle.id)}
                        onConfirm={async () => {
                          failures.succeed(vehicle.id);
                          try {
                            await api.deleteVehicle(vehicle.id);
                            changed();
                          } catch (refused) {
                            failures.fail(vehicle.id, t('plates.delete'), reasonOf(refused));
                          }
                        }}
                      >
                        {t('plates.deleteVehicle')} {t('filters.namedStay', { name: vehicle.name })}
                      </ConfirmAction>
                    </ActionLinks>
                  )
                }
              >
                <p className={styles.plateTexts}>{vehicle.texts.join(', ')}</p>
                {vehicle.lists.length > 0 && (
                  <p className={styles.facts}>
                    {vehicle.lists.map((list) => (
                      <Badge key={list.id} tone="neutral">
                        {list.name}
                      </Badge>
                    ))}
                  </p>
                )}
                <div className={styles.newFilter}>
                  <NamedFilterAction id={vehicle.id} name={vehicle.name} />
                </div>
              </Card>
            ))}
          </div>
        ))}
      {failures.announcer}
      {editing !== null && (
        <VehicleDialog
          vehicle={editing === 'new' ? null : editing}
          onSaved={() => {
            setEditing(null);
            changed();
          }}
          onClose={() => {
            setEditing(null);
          }}
        />
      )}
    </>
  );
}
