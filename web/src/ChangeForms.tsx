import { useState } from 'react';
import { actions, kinds } from './changes';
import type { ChangeKind, ChangeStep, PlannedService } from './changes';
import { disciplines } from './plan';
import type { Discipline } from './plan';

export interface RequestContent {
  serviceId: string | null; kind: ChangeKind; discipline: Discipline | null; askedBy: string; askedOn: string; reason: string;
  currentDelivery: string; requested: string; weeklyVisits: number | null; familyPriority: string; wantedFrom: string;
}

export interface StepContent { step: ChangeStep; occurredOn: string; reference: string | null; note: string | null; rightsFollowUp: string | null }

function Text({ id, label, value, set, busy, min = 3, max = 500, required = true }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; min?: number; max?: number; required?: boolean;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} required={required} minLength={min} maxLength={max} autoComplete="off" value={value} disabled={busy}
      onChange={e => set(e.target.value)} />
  </>;
}

export function RequestForm({ services, today, busy, onSubmit, onCancel }: {
  services: PlannedService[]; today: string; busy: boolean; onSubmit: (content: RequestContent) => void; onCancel: () => void;
}) {
  const [kind, setKind] = useState<ChangeKind | ''>('');
  const [service, setService] = useState('');
  const [discipline, setDiscipline] = useState('');
  const [askedBy, setAskedBy] = useState('');
  const [askedOn, setAskedOn] = useState('');
  const [reason, setReason] = useState('');
  const [current, setCurrent] = useState('');
  const [requested, setRequested] = useState('');
  const [visits, setVisits] = useState('');
  const [priority, setPriority] = useState('');
  const [wanted, setWanted] = useState('');
  const supplemental = kind === 'supplemental_evaluation';
  return <form className="operational-form" aria-label="Change request" onSubmit={event => {
    event.preventDefault();
    if (!kind) return;
    onSubmit({
      kind, serviceId: supplemental ? null : service, discipline: supplemental ? discipline as Discipline : null, askedBy: askedBy.trim(),
      askedOn, reason: reason.trim(), currentDelivery: current.trim(), requested: requested.trim(),
      weeklyVisits: kind === 'frequency' ? Number(visits) : null, familyPriority: priority.trim(), wantedFrom: wanted
    });
  }}>
    <label htmlFor="change-kind">What should change</label>
    <select id="change-kind" required value={kind} disabled={busy} onChange={e => setKind(e.target.value as ChangeKind)}>
      <option value="">Select a change</option>
      {Object.entries(kinds).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    {supplemental
      ? <><label htmlFor="change-discipline">Evaluation of</label>
        <select id="change-discipline" required value={discipline} disabled={busy} onChange={e => setDiscipline(e.target.value)}>
          <option value="">Select a discipline</option>
          {(['speech', 'special_instruction', 'physical_therapy', 'occupational_therapy'] as const)
            .map(value => <option key={value} value={value}>{disciplines[value]}</option>)}
        </select></>
      : <><label htmlFor="change-service">Service</label>
        <select id="change-service" required value={service} disabled={busy} onChange={e => setService(e.target.value)}>
          <option value="">Select a service</option>
          {services.map(item => <option key={item.id} value={item.id}>{disciplines[item.discipline]}, {item.frequency}</option>)}
        </select></>}
    <Text id="change-asked-by" label="Who asked, for example the parent" value={askedBy} set={setAskedBy} busy={busy} min={2} max={200} />
    <label htmlFor="change-asked-on">Asked on</label>
    <input id="change-asked-on" type="date" required max={today} value={askedOn} disabled={busy} onChange={e => setAskedOn(e.target.value)} />
    <Text id="change-reason" label="Why they ask" value={reason} set={setReason} busy={busy} min={12} />
    <Text id="change-current" label="What the child receives now" value={current} set={setCurrent} busy={busy} />
    <Text id="change-requested" label="What they ask for" value={requested} set={setRequested} busy={busy} />
    {kind === 'frequency' && <>
      <label htmlFor="change-visits">Visits a week asked for</label>
      <input id="change-visits" type="number" required min={0} max={14} value={visits} disabled={busy} onChange={e => setVisits(e.target.value)} />
    </>}
    <Text id="change-priority" label="What matters most to the family" value={priority} set={setPriority} busy={busy} max={300} />
    <label htmlFor="change-wanted">Wanted from</label>
    <input id="change-wanted" type="date" required min={askedOn || undefined} value={wanted} disabled={busy} onChange={e => setWanted(e.target.value)} />
    <div className="action-row">
      <button type="submit" className="primary-button" disabled={busy}>Record the request</button>
      <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
    </div>
  </form>;
}

export function StepForm({ id, step, earliest, today, busy, onSubmit }: {
  id: string; step: ChangeStep; earliest: string; today: string; busy: boolean; onSubmit: (content: StepContent) => void;
}) {
  const [on, setOn] = useState('');
  const [reference, setReference] = useState('');
  const [note, setNote] = useState('');
  const [rights, setRights] = useState('');
  const needsReference = step === 'submitted' || step === 'approved';
  const decided = step === 'returned' || step === 'denied';
  const noteLabel = decided ? 'Reason given' : step === 'family_informed' ? 'How the family was told' : 'Note, if needed';
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ step, occurredOn: on, reference: reference.trim() || null, note: note.trim() || null, rightsFollowUp: decided ? rights.trim() : null });
  }}>
    <label htmlFor={`${step}-on-${id}`}>Date</label>
    <input id={`${step}-on-${id}`} type="date" required min={earliest} max={today} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    <Text id={`${step}-reference-${id}`} label={needsReference ? 'Reference, such as the EIOD number' : 'Reference, if any'} value={reference}
      set={setReference} busy={busy} min={1} max={200} required={needsReference} />
    <Text id={`${step}-note-${id}`} label={noteLabel} value={note} set={setNote} busy={busy} min={12}
      required={decided || step === 'family_informed'} />
    {decided && <Text id={`${step}-rights-${id}`} label="Rights follow-up, such as mediation or a hearing" value={rights} set={setRights}
      busy={busy} min={12} />}
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>{actions[step]}</button></div>
  </form>;
}
