import { useState } from 'react';
import { actions, kinds } from './changes';
import type { ChangeKind, ChangeRequest, ChangeStep, PlanChanges, PlannedService } from './changes';
import { disciplines, places } from './plan';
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

export interface OfficialContent {
  planDocumentId: string; authorizationDocumentId: string; effectiveOn: string; frequency: string; weeklyVisits: number; minutes: number;
  mode: string; location: string; authorizationEndsOn: string; authorizationUnits: number;
}

function Choice({ id, label, value, set, busy, options }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; options: { value: string; label: string }[];
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <select id={id} required value={value} disabled={busy} onChange={e => set(e.target.value)}>
      <option value="">Select one</option>
      {options.map(item => <option key={item.value} value={item.value}>{item.label}</option>)}
    </select>
  </>;
}

function Count({ id, label, value, set, busy, min, max }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; min: number; max: number;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} type="number" required min={min} max={max} value={value} disabled={busy} onChange={e => set(e.target.value)} />
  </>;
}

// The official plan and authorization, as written on the documents the coordinator received.
export function OfficialForm({ id, service, request, documents, busy, onSubmit }: {
  id: string; service: PlannedService | undefined; request: ChangeRequest; documents: PlanChanges['documents']; busy: boolean;
  onSubmit: (content: OfficialContent) => void;
}) {
  const [plan, setPlan] = useState('');
  const [letter, setLetter] = useState('');
  const [on, setOn] = useState(request.wantedFrom);
  const [frequency, setFrequency] = useState(service?.frequency ?? '');
  const [visits, setVisits] = useState(request.weeklyVisits === null ? '' : String(request.weeklyVisits));
  const [minutes, setMinutes] = useState(service ? String(service.minutes) : '');
  const [mode, setMode] = useState(service?.mode ?? '');
  const [location, setLocation] = useState(service?.location ?? '');
  const [ends, setEnds] = useState(service?.authorization?.endsOn ?? '');
  const [units, setUnits] = useState('');
  const pick = (kind: string) => documents.filter(item => item.kind === kind).map(item => ({ value: item.id, label: item.label }));
  return <form className="operational-form" aria-label={`Official change for ${request.id}`} onSubmit={event => {
    event.preventDefault();
    onSubmit({
      planDocumentId: plan, authorizationDocumentId: letter, effectiveOn: on, frequency: frequency.trim(), weeklyVisits: Number(visits),
      minutes: Number(minutes), mode, location: location.trim(), authorizationEndsOn: ends, authorizationUnits: Number(units)
    });
  }}>
    {documents.length === 0 && <p className="muted">File the official plan and authorization on the documents page. A supervisor verifies them first.</p>}
    <Choice id={`official-plan-${id}`} label="Official plan, verified" value={plan} set={setPlan} busy={busy} options={pick('family_plan')} />
    <Choice id={`official-letter-${id}`} label="Official authorization, verified" value={letter} set={setLetter} busy={busy} options={pick('authorization')} />
    <label htmlFor={`official-on-${id}`}>In effect from</label>
    <input id={`official-on-${id}`} type="date" required min={request.askedOn} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    <Text id={`official-frequency-${id}`} label="Frequency as written, such as 1x weekly" value={frequency} set={setFrequency} busy={busy} min={2} max={100} />
    <Count id={`official-visits-${id}`} label="Visits a week" value={visits} set={setVisits} busy={busy} min={0} max={14} />
    <Count id={`official-minutes-${id}`} label="Minutes a visit" value={minutes} set={setMinutes} busy={busy} min={1} max={480} />
    <Choice id={`official-mode-${id}`} label="Where or how" value={mode} set={setMode} busy={busy}
      options={Object.entries(places).map(([value, label]) => ({ value, label }))} />
    <Text id={`official-location-${id}`} label="Place" value={location} set={setLocation} busy={busy} min={2} max={200} />
    <label htmlFor={`official-ends-${id}`}>Authorization ends on</label>
    <input id={`official-ends-${id}`} type="date" required min={on || undefined} value={ends} disabled={busy} onChange={e => setEnds(e.target.value)} />
    <Count id={`official-units-${id}`} label="Units authorized" value={units} set={setUnits} busy={busy} min={0} max={10000} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Enter the official change</button></div>
  </form>;
}
