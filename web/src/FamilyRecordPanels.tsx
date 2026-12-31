import { describeEntry, kindName, planAddressText } from './family';
import type { FamilyEntry, FamilyKind, FamilyRecord } from './family';
import type { FamilyEdit } from './FamilyRecordForm';
import { EmptyState, Panel } from './WorkspaceComponents';

const kinds: { kind: FamilyKind; title: string; empty: string }[] = [
  { kind: 'address', title: 'Address', empty: 'No address recorded.' },
  { kind: 'caregiver', title: 'Caregivers', empty: 'No caregiver recorded.' },
  { kind: 'language', title: 'Language', empty: 'No language recorded.' },
  { kind: 'insurance', title: 'Insurance', empty: 'No insurance recorded.' },
  { kind: 'notice', title: 'Notices given to the family', empty: 'No notice recorded.' }
];

// A family has several of these.
const many: FamilyKind[] = ['caregiver', 'insurance', 'notice'];

const changeName = { new: 'Recorded', correction: 'Corrected', end: 'Ended' };

export function FamilyRecordPanels({ record, busy, onEdit }: {
  record: FamilyRecord; busy: boolean; onEdit: (edit: FamilyEdit) => void;
}) {
  const button = (label: string, name: string, edit: FamilyEdit) => <button className="secondary-button" disabled={busy}
    aria-label={name} onClick={() => onEdit(edit)}>{label}</button>;

  return <>{kinds.map(({ kind, title, empty }) => {
    const entries = record.records.filter(entry => entry.kind === kind);
    const current = entries.filter(entry => entry.current && entry.change !== 'end');
    return <Panel title={title} key={kind}>
      {kind === 'address' && record.planAddress && record.planAddress.status !== 'same' && <div className="notice" data-plan-address={record.planAddress.status}>
        <p><strong>{planAddressText[record.planAddress.status]}</strong> The plan was signed on {record.planAddress.signedOn}
          {record.planAddress.address && <>, when the address was {describeEntry('address', record.planAddress.address)}</>}.
          {' '}Services at home in this plan: {record.planAddress.homeServices}. The plan itself did not change.</p>
      </div>}
      {current.length === 0 && <EmptyState message={empty} />}
      {current.map(entry => <article className="commitment-row" key={entry.subject} data-family={kind}>
        <p><strong>{describeEntry(kind, entry.details)}</strong></p>
        <p className="muted">{kind === 'notice' ? 'Given on' : 'Since'} {entry.validFrom}. {kind === 'notice' ? 'Documented in' : 'Source'}: {entry.source}</p>
        {record.canEdit && <div className="action-row">
          {kind !== 'notice' && button('Record a change', `Record a change of ${label(entry)}`, { kind, change: 'new', entry })}
          {button('Correct a mistake', `Correct a mistake in ${label(entry)}`, { kind, change: 'correction', entry })}
          {kind === 'caregiver' && button('End the role', `End the role of ${label(entry)}`, { kind, change: 'end', entry })}
          {kind === 'insurance' && button('Record the end', `Record the end of ${label(entry)}`, { kind, change: 'end', entry })}
        </div>}
      </article>)}
      {record.canEdit && (many.includes(kind) || current.length === 0) && <div className="action-row">
        {button(`Add ${kindName[kind].toLowerCase()}`, `Add ${kindName[kind].toLowerCase()}`, { kind, change: 'new', entry: null })}</div>}
      {entries.length > 0 && <details>
        <summary>History of {title.toLowerCase()} ({entries.length})</summary>
        <ul>{entries.map(entry => <li key={entry.id}>
          {entry.validFrom}: {entry.change === 'end' ? `${earlierName(record, entry)} ${kind === 'caregiver' ? 'is no longer a caregiver' : 'has ended'}` : describeEntry(kind, entry.details)}.
          {' '}{changeName[entry.change]} by {entry.by}, {new Date(entry.at).toLocaleString()}. Source: {entry.source}.
          {entry.replaced && <strong> Replaced by a correction.</strong>}
        </li>)}</ul>
      </details>}
    </Panel>;
  })}</>;
}

const label = (entry: FamilyEntry) => entry.details?.name
  ?? (many.includes(entry.kind) ? describeEntry(entry.kind, entry.details) : `the ${kindName[entry.kind].toLowerCase()}`);

function earlierName(record: FamilyRecord, ended: FamilyEntry) {
  const earlier = record.records.find(entry => entry.subject === ended.subject && entry.details && !entry.replaced);
  return earlier ? label(earlier) : 'This entry';
}
