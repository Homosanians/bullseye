import { InfoTip } from '../components/InfoTip';
import { SearchField } from '../components/SearchField';
import { DoDont } from './DoDont';

const noop = () => undefined;

/** The search field and its (i): beside it, or pushed to the end of a stretched box. */
function Row({ stretched }: { stretched: boolean }) {
  return (
    <div style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-2)' }}>
      <form
        role="search"
        style={stretched ? { flex: '1 1 auto', maxWidth: 420 } : { flex: '0 1 auto' }}
      >
        <SearchField
          label="Search plates"
          placeholder="Plate, such as A12?BC45"
          value=""
          onChange={noop}
        />
      </form>
      <InfoTip about="Recent reads">Reads are kept as long as their events.</InfoTip>
    </div>
  );
}

export function InfoBesideSpecimen() {
  return (
    <DoDont
      good={{
        example: <Row stretched={false} />,
        why: 'the (i) follows the field it explains, one small gap away.',
      }}
      bad={{
        example: <Row stretched />,
        why: "the field's box stretched past the field: the (i) floats at the end of an empty stretch, far from what it explains.",
      }}
    />
  );
}
