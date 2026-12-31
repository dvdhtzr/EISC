import { useState } from 'react';
import { disciplines, places } from './plan';
import type { CasePlan, Discipline, FirstAuthorization, Mode, PlanContent, PlanEntry, PlanService } from './plan';
import { Panel } from './WorkspaceComponents';

interface ServiceFields {
  key: number; discipline: Discipline | ''; answer: '' | 'accepted' | 'declined'; weeklyVisits: string; minutes: string;
  mode: Mode | ''; location: string; authorized: boolean; number: string; startsOn: string; endsOn: string; units: string;
}

const emptyService = (key: number): ServiceFields => ({
  key, discipline: '', answer: '', weeklyVisits: '', minutes: '', mode: '', location: '', authorized: false,
  number: '', startsOn: '', endsOn: '', units: ''
});

const fromService = (item: PlanService, key: number): ServiceFields => ({
  key, discipline: item.discipline, answer: item.accepted ? 'accepted' : 'declined', weeklyVisits: item.weeklyVisits?.toString() ?? '',
  minutes: item.minutes.toString(), mode: item.mode, location: item.location ?? '', authorized: item.authorization !== null,
  number: item.authorization?.number ?? '', startsOn: item.authorization?.startsOn ?? '', endsOn: item.authorization?.endsOn ?? '',
  units: item.authorization?.units.toString() ?? ''
});

const needsLocation = (mode: string) => mode === 'community' || mode === 'facility';

// What was hidden by another answer is left out.
function toService(item: ServiceFields): PlanService {
  const coordination = item.discipline === 'service_coordination', accepted = item.answer === 'accepted';
  return {
    discipline: item.discipline as Discipline, accepted, minutes: Number(item.minutes),
    weeklyVisits: coordination ? null : Number(item.weeklyVisits),
    mode: coordination ? 'coordination' : item.mode as Mode,
    location: !coordination && needsLocation(item.mode) ? item.location.trim() : null,
    authorization: accepted && item.authorized
      ? { number: item.number.trim(), startsOn: item.startsOn, endsOn: item.endsOn, units: Number(item.units) } : null
  };
}

/** Earlier is a rejected entry, so that the coordinator corrects it and does not type everything again. */
export function PlanForm({ plan, earlier, busy, onSubmit, onCancel }: {
  plan: CasePlan; earlier?: PlanEntry; busy: boolean; onSubmit: (content: PlanContent) => void; onCancel: () => void;
}) {
  const [documentId, setDocumentId] = useState(plan.documents.some(item => item.id === earlier?.document.id) ? earlier!.document.id : '');
  const [dates, setDates] = useState({ signedOn: earlier?.signedOn ?? '', effectiveFrom: earlier?.effectiveFrom ?? '', effectiveTo: earlier?.effectiveTo ?? '' });
  const [outcomes, setOutcomes] = useState((earlier?.outcomes ?? ['']).map((text, key) => ({ key, text })));
  const [services, setServices] = useState(earlier ? earlier.services.map((item, key) => fromService(item, key)) : [emptyService(0)]);
  const nextKey = (items: { key: number }[]) => Math.max(...items.map(item => item.key)) + 1;
  const change = (key: number, value: Partial<ServiceFields>) =>
    setServices(services.map(item => item.key === key ? { ...item, ...value } : item));
  const date = (name: keyof typeof dates, label: string, min: string, max?: string, required = true) => <>
    <label htmlFor={`plan-${name}`}>{label}</label>
    <input id={`plan-${name}`} type="date" required={required} min={min || undefined} max={max} value={dates[name]} disabled={busy}
      onChange={event => setDates({ ...dates, [name]: event.target.value })} />
  </>;

  return <Panel title="Enter the signed plan">
    <form className="operational-form" onSubmit={event => {
      event.preventDefault();
      onSubmit({ documentId, signedOn: dates.signedOn, effectiveFrom: dates.effectiveFrom, effectiveTo: dates.effectiveTo || null,
        outcomes: outcomes.map(item => item.text.trim()), services: services.map(toService) });
    }}>
      <p>Enter what the signed plan says. Nothing changes until a supervisor compares it with the original.</p>
      <label htmlFor="plan-document">Signed plan</label>
      <select id="plan-document" required value={documentId} disabled={busy} onChange={event => setDocumentId(event.target.value)}>
        <option value="">Select a document</option>
        {plan.documents.map(item => <option key={item.id} value={item.id}>{item.label}</option>)}
      </select>
      {plan.documents.length === 0 && <p className="muted">
        This case has no verified plan yet. File it under Documents as a family plan and ask a supervisor to verify it.</p>}
      {date('signedOn', 'Signed on', plan.referralDate, plan.today)}
      {date('effectiveFrom', 'Effective from', dates.signedOn)}
      {date('effectiveTo', 'Effective to (optional)', dates.effectiveFrom, undefined, false)}

      <fieldset>
        <legend>Outcomes</legend>
        {outcomes.map(({ key, text }, index) => <div key={key}>
          <label htmlFor={`plan-outcome-${key}`}>Outcome {index + 1}</label>
          <input id={`plan-outcome-${key}`} required minLength={5} maxLength={500} autoComplete="off" value={text} disabled={busy}
            onChange={event => setOutcomes(outcomes.map(item => item.key === key ? { key, text: event.target.value } : item))} />
          {outcomes.length > 1 && <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
            onClick={() => setOutcomes(outcomes.filter(item => item.key !== key))}>Remove outcome {index + 1}</button></div>}
        </div>)}
        {outcomes.length < 20 && <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
          onClick={() => setOutcomes([...outcomes, { key: nextKey(outcomes), text: '' }])}>Add outcome</button></div>}
      </fieldset>

      {services.map((item, index) => <ServiceFieldset key={item.key} item={item} number={index + 1} busy={busy}
        onChange={value => change(item.key, value)}
        onRemove={services.length > 1 ? () => setServices(services.filter(other => other.key !== item.key)) : undefined} />)}

      <div className="action-row">
        {services.length < 20 && <button type="button" className="secondary-button" disabled={busy}
          onClick={() => setServices([...services, emptyService(nextKey(services))])}>Add service</button>}
        <button type="submit" className="primary-button" disabled={busy}>Send for approval</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}

function ServiceFieldset({ item, number, busy, onChange, onRemove }: {
  item: ServiceFields; number: number; busy: boolean; onChange: (value: Partial<ServiceFields>) => void; onRemove?: () => void;
}) {
  const id = (name: string) => `plan-service-${item.key}-${name}`;
  const coordination = item.discipline === 'service_coordination';
  const input = (name: 'weeklyVisits' | 'minutes' | 'location' | 'number' | 'startsOn' | 'endsOn' | 'units', label: string, rules: object) => <>
    <label htmlFor={id(name)}>{label}</label>
    <input id={id(name)} required autoComplete="off" {...rules} value={item[name]} disabled={busy}
      onChange={event => onChange({ [name]: event.target.value })} />
  </>;
  const choice = (name: 'discipline' | 'answer' | 'mode', label: string, options: Record<string, string>) => <>
    <label htmlFor={id(name)}>{label}</label>
    <select id={id(name)} required value={item[name]} disabled={busy} onChange={event => onChange({ [name]: event.target.value })}>
      <option value="">Select one</option>
      {Object.entries(options).map(([value, text]) => <option key={value} value={value}>{text}</option>)}
    </select>
  </>;

  return <fieldset>
    <legend>Service {number}</legend>
    {choice('discipline', 'Service', disciplines)}
    {choice('answer', 'The family\'s answer', { accepted: 'Accepted', declined: 'Declined' })}
    {!coordination && input('weeklyVisits', 'Visits a week', { type: 'number', min: 1, max: 14 })}
    {input('minutes', coordination ? 'Minutes in a unit' : 'Minutes a visit', { type: 'number', min: 1, max: 480 })}
    {!coordination && choice('mode', 'Where', places)}
    {!coordination && needsLocation(item.mode) && input('location', 'Name of the place', { minLength: 2, maxLength: 200 })}
    {item.answer === 'accepted' && <>
      <label className="confirm-line"><input type="checkbox" checked={item.authorized} disabled={busy}
        onChange={event => onChange({ authorized: event.target.checked })} /> The authorization is known</label>
      {item.authorized ? <>
        {input('number', 'Authorization number', { minLength: 2, maxLength: 50, pattern: '[A-Za-z0-9][A-Za-z0-9.\\/\\-]*',
          title: 'Letters, digits, periods, slashes and hyphens' })}
        {input('startsOn', 'Authorized from', { type: 'date' })}
        {input('endsOn', 'Authorized to', { type: 'date', min: item.startsOn || undefined })}
        {input('units', 'Authorized units', { type: 'number', min: 1, max: 10000 })}
      </> : <p className="muted">Staffing stays blocked for this service until an authorization is recorded.</p>}
    </>}
    {item.answer === 'declined' && <p className="muted">The answer is kept. The service cannot be staffed or billed.</p>}
    {onRemove && <div className="action-row"><button type="button" className="secondary-button" disabled={busy} onClick={onRemove}>Remove service {number}</button></div>}
  </fieldset>;
}

export interface AuthorizationFields extends FirstAuthorization { serviceId: string; documentId: string }

/** A first authorization that arrives after the plan was approved. */
export function AuthorizationForm({ plan, busy, onSubmit, onCancel }: {
  plan: CasePlan; busy: boolean; onSubmit: (fields: AuthorizationFields) => void; onCancel: () => void;
}) {
  const [fields, setFields] = useState({ serviceId: '', documentId: '', number: '', startsOn: '', endsOn: '', units: '' });
  const set = (name: keyof typeof fields) => (event: { target: { value: string } }) => setFields({ ...fields, [name]: event.target.value });

  return <Panel title="Add an authorization">
    <form className="operational-form" onSubmit={event => {
      event.preventDefault();
      onSubmit({ ...fields, number: fields.number.trim(), units: Number(fields.units) });
    }}>
      <label htmlFor="late-document">Authorization document</label>
      <select id="late-document" required value={fields.documentId} disabled={busy} onChange={set('documentId')}>
        <option value="">Select a document</option>
        {plan.authorizationDocuments.map(item => <option key={item.id} value={item.id}>{item.label}</option>)}
      </select>
      {plan.authorizationDocuments.length === 0 && <p className="muted">
        This case has no verified authorization yet. File it under Documents and ask a supervisor to verify it.</p>}
      <label htmlFor="late-service">Service</label>
      <select id="late-service" required value={fields.serviceId} disabled={busy} onChange={set('serviceId')}>
        <option value="">Select a service</option>
        {plan.waiting.map(item => <option key={item.id} value={item.id}>{disciplines[item.discipline]}</option>)}
      </select>
      <label htmlFor="late-number">Authorization number</label>
      <input id="late-number" required minLength={2} maxLength={50} pattern="[A-Za-z0-9][A-Za-z0-9.\/\-]*" title="Letters, digits, periods, slashes and hyphens"
        autoComplete="off" value={fields.number} disabled={busy} onChange={set('number')} />
      <label htmlFor="late-starts">Authorized from</label>
      <input id="late-starts" type="date" required value={fields.startsOn} disabled={busy} onChange={set('startsOn')} />
      <label htmlFor="late-ends">Authorized to</label>
      <input id="late-ends" type="date" required min={fields.startsOn || undefined} value={fields.endsOn} disabled={busy} onChange={set('endsOn')} />
      <label htmlFor="late-units">Authorized units</label>
      <input id="late-units" type="number" required min={1} max={10000} value={fields.units} disabled={busy} onChange={set('units')} />
      <div className="action-row">
        <button type="submit" className="primary-button" disabled={busy}>Send for approval</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}
