import { useState } from 'react';
import type { FormEvent } from 'react';
import { describeOffer, disciplines, places } from './plan';
import type { CasePlan, Discipline, EarlyOffer, Mode } from './plan';
import { EmptyState, Panel } from './WorkspaceComponents';

export type OfferFields = Pick<EarlyOffer, 'offeredBy' | 'discipline' | 'weeklyVisits' | 'minutes' | 'mode' | 'offeredOn' | 'source' | 'note'>;
export interface OfferEndFields { reason: string; note: string }

const time = (value: string) => new Date(value).toLocaleString();

export function OfferForm({ plan, busy, onSubmit, onCancel }: {
  plan: CasePlan; busy: boolean; onSubmit: (fields: OfferFields) => void; onCancel: () => void;
}) {
  const [fields, setFields] = useState({ offeredBy: '', discipline: '', weeklyVisits: '', minutes: '', mode: '', offeredOn: '', source: '', note: '' });
  const set = (name: keyof typeof fields) => (event: { target: { value: string } }) => setFields({ ...fields, [name]: event.target.value });
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onSubmit({
      offeredBy: fields.offeredBy.trim(), discipline: fields.discipline as Discipline, weeklyVisits: Number(fields.weeklyVisits),
      minutes: fields.minutes ? Number(fields.minutes) : null, mode: fields.mode ? fields.mode as Mode : null,
      offeredOn: fields.offeredOn, source: fields.source.trim(), note: fields.note.trim() || null
    });
  };

  return <Panel title="Record an offer">
    <form className="operational-form" onSubmit={submit}>
      <p>Record what a therapist or agency offered before the plan. It approves no visits and starts no service.</p>
      <label htmlFor="offer-by">Who offers</label>
      <input id="offer-by" required minLength={2} maxLength={200} autoComplete="off" value={fields.offeredBy} disabled={busy} onChange={set('offeredBy')} />
      <label htmlFor="offer-service">Service</label>
      <select id="offer-service" required value={fields.discipline} disabled={busy} onChange={set('discipline')}>
        <option value="">Select a service</option>
        {Object.entries(disciplines).filter(([value]) => value !== 'service_coordination')
          .map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <label htmlFor="offer-visits">Visits a week offered</label>
      <input id="offer-visits" type="number" required min={1} max={14} value={fields.weeklyVisits} disabled={busy} onChange={set('weeklyVisits')} />
      <label htmlFor="offer-minutes">Minutes a visit (optional)</label>
      <input id="offer-minutes" type="number" min={1} max={480} value={fields.minutes} disabled={busy} onChange={set('minutes')} />
      <label htmlFor="offer-mode">Where (optional)</label>
      <select id="offer-mode" value={fields.mode} disabled={busy} onChange={set('mode')}>
        <option value="">Not known</option>
        {Object.entries(places).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <label htmlFor="offer-on">Offered on</label>
      <input id="offer-on" type="date" required min={plan.referralDate} max={plan.today} value={fields.offeredOn} disabled={busy} onChange={set('offeredOn')} />
      <label htmlFor="offer-source">Who told you, and how</label>
      <input id="offer-source" required minLength={3} maxLength={200} autoComplete="off" value={fields.source} disabled={busy} onChange={set('source')} />
      <label htmlFor="offer-note">Days, times and limits (optional)</label>
      <textarea id="offer-note" rows={2} maxLength={500} value={fields.note} disabled={busy} onChange={set('note')} />
      <div className="action-row">
        <button type="submit" className="primary-button" disabled={busy}>Save offer</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}

function OfferEndForm({ busy, onSubmit, onCancel }: { busy: boolean; onSubmit: (fields: OfferEndFields) => void; onCancel: () => void }) {
  const [reason, setReason] = useState('');
  const [note, setNote] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ reason, note: note.trim() });
  }}>
    <label htmlFor="offer-end">Why it no longer stands</label>
    <select id="offer-end" required value={reason} disabled={busy} onChange={event => setReason(event.target.value)}>
      <option value="">Select a reason</option>
      <option value="withdrawn">It was withdrawn</option>
      <option value="mistake">It was entered by mistake</option>
    </select>
    <label htmlFor="offer-end-note">What happened</label>
    <input id="offer-end-note" required minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy} onChange={event => setNote(event.target.value)} />
    <div className="action-row">
      <button type="submit" className="primary-button" disabled={busy}>End offer</button>
      <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
    </div>
  </form>;
}

const offerStatus = ({ ended }: EarlyOffer) => !ended ? 'Reported, not verified' : ended.reason === 'withdrawn' ? 'Withdrawn' : 'Entered by mistake';

/** Offers from before the plan. They are reports, and stay apart from the services of the plan. */
export function EarlyOffers({ plan, busy, ending, onEnding, onEnd }: {
  plan: CasePlan; busy: boolean; ending: string; onEnding: (id: string) => void; onEnd: (id: string, fields: OfferEndFields) => void;
}) {
  return <Panel title="Offers before the plan">
    {plan.hasPlan
      ? <p>This case has a plan now, and these offers are not part of it. Ask again, and record the new answer under Staffing.</p>
      : <p><strong>Approved visits: none. Services started: none.</strong> An offer changes neither.</p>}
    {plan.offers.length === 0 && <EmptyState message="No offer was recorded." />}
    {plan.offers.map(offer => <article className="commitment-row" key={offer.id} data-offer={offer.ended?.reason ?? 'open'}>
      <h3>{disciplines[offer.discipline]}: {offer.offeredBy}</h3>
      <p><strong>{offerStatus(offer)}</strong> · {describeOffer(offer)}</p>
      <p>Offered on {offer.offeredOn}. {offer.source}. Entered by {offer.enteredBy}, {time(offer.enteredAt)}.</p>
      {offer.note && <p>{offer.note}</p>}
      {offer.ended && <p>Ended by {offer.ended.by}, {time(offer.ended.at)}: {offer.ended.note}</p>}
      {offer.canEnd && (ending === offer.id
        ? <OfferEndForm busy={busy} onSubmit={fields => onEnd(offer.id, fields)} onCancel={() => onEnding('')} />
        : <div className="action-row"><button className="secondary-button" disabled={busy} onClick={() => onEnding(offer.id)}
            aria-label={`End offer of ${offer.offeredBy}, ${disciplines[offer.discipline].toLowerCase()}, entered ${time(offer.enteredAt)}`}>End offer</button></div>)}
    </article>)}
  </Panel>;
}
