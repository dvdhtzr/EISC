import { useState } from 'react';
import type { FormEvent } from 'react';
import { channels, committee, consentFields, consentPurpose, consentPurposes } from './consent';
import type { CaseConsents, ConsentItem, ConsentScope } from './consent';
import { disciplines } from './plan';
import { Panel } from './WorkspaceComponents';

export interface ConsentFields extends ConsentScope { serviceId: string; purpose: string; signerId: string; signedOn: string; documentId: string }
export interface RefusalFields { serviceId: string; purpose: string; toldOn: string; source: string }
export interface WithdrawalFields { toldOn: string; source: string }

const lines = (value: string) => value.split('\n').map(item => item.trim()).filter(Boolean);

function ServiceSelect({ data, value, busy, onChange }: { data: CaseConsents; value: string; busy: boolean; onChange: (value: string) => void }) {
  return <>
    <label htmlFor="consent-service">Service</label>
    <select id="consent-service" required value={value} disabled={busy} onChange={event => onChange(event.target.value)}>
      <option value="">Select a service</option>
      {data.services.map(item => <option key={item.id} value={item.id}>{disciplines[item.discipline]}</option>)}
    </select>
    {data.services.length === 0 && <p className="muted">This case has no services yet. They come from the signed family plan.</p>}
  </>;
}

export function ConsentForm({ data, busy, onSubmit, onCancel }: {
  data: CaseConsents; busy: boolean; onSubmit: (fields: ConsentFields) => void; onCancel: () => void;
}) {
  const [fields, setFields] = useState({ serviceId: '', purpose: '', signerId: '', signedOn: '', documentId: '', channel: '', recipients: '', other: '' });
  const [toCommittee, setToCommittee] = useState(false);
  const [details, setDetails] = useState<string[]>([]);
  const signers = data.services.find(item => item.id === fields.serviceId)?.signers ?? [];
  const purposes = [...new Set([...Object.keys(consentPurposes), ...signers.map(item => item.purpose)])];
  const allowed = signers.filter(item => item.purpose === fields.purpose);
  const recipients = [...new Set([...(toCommittee ? [committee] : []), ...lines(fields.recipients)])];
  const permitted = [...new Set([...details, ...lines(fields.other)])];
  const set = (name: keyof typeof fields) => (event: { target: { value: string } }) => setFields({ ...fields, [name]: event.target.value });
  const submit = (event: FormEvent) => {
    event.preventDefault();
    const { serviceId, purpose, signerId, signedOn, documentId, channel } = fields;
    onSubmit({ serviceId, purpose, signerId, signedOn, documentId, channel, recipients, fields: permitted });
  };

  return <Panel title="Record a signed consent">
    <form className="operational-form" onSubmit={submit}>
      <p>Enter what the form says. It counts when a supervisor has compared it with the original.</p>
      <label htmlFor="consent-document">Signed form</label>
      <select id="consent-document" required value={fields.documentId} disabled={busy} onChange={set('documentId')}>
        <option value="">Select a document</option>
        {data.documents.map(item => <option key={item.id} value={item.id}>{item.label}</option>)}
      </select>
      {data.documents.length === 0 && <p className="muted">
        This case has no verified consent form yet. File it under Documents and ask a supervisor to verify it.</p>}
      <ServiceSelect data={data} value={fields.serviceId} busy={busy} onChange={serviceId => setFields({ ...fields, serviceId, signerId: '' })} />
      <label htmlFor="consent-purpose">Purpose</label>
      <select id="consent-purpose" required value={fields.purpose} disabled={busy}
        onChange={event => setFields({ ...fields, purpose: event.target.value, signerId: '' })}>
        <option value="">Select a purpose</option>
        {purposes.map(value => <option key={value} value={value}>{consentPurpose(value)}</option>)}
      </select>
      <label htmlFor="consent-signer">Who signed</label>
      <select id="consent-signer" required value={fields.signerId} disabled={busy} onChange={set('signerId')}>
        <option value="">Select a person</option>
        {allowed.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
      </select>
      {fields.serviceId && fields.purpose && allowed.length === 0 && <p className="muted">
        Nobody may sign for this service and purpose yet. A supervisor records who may decide on the evidence page.</p>}
      <label htmlFor="consent-signed">Signed on</label>
      <input id="consent-signed" type="date" required min={data.referralDate} max={data.today} value={fields.signedOn} disabled={busy} onChange={set('signedOn')} />

      <fieldset>
        <legend>Who may receive information</legend>
        <label className="confirm-line"><input type="checkbox" checked={toCommittee} disabled={busy}
          onChange={event => setToCommittee(event.target.checked)} /> Preschool committee (CPSE)</label>
        <label htmlFor="consent-recipients">Other recipients, one on each line</label>
        <textarea id="consent-recipients" rows={2} required={!toCommittee} value={fields.recipients} disabled={busy} onChange={set('recipients')} />
      </fieldset>
      <fieldset>
        <legend>What they may receive</legend>
        {Object.entries(consentFields).map(([value, label]) => <label className="confirm-line" key={value}>
          <input type="checkbox" checked={details.includes(value)} disabled={busy}
            onChange={event => setDetails(event.target.checked ? [...details, value] : details.filter(item => item !== value))} /> {label}</label>)}
        <label htmlFor="consent-other">Other details, one on each line</label>
        <textarea id="consent-other" rows={2} required={details.length === 0} value={fields.other} disabled={busy} onChange={set('other')} />
      </fieldset>
      <label htmlFor="consent-channel">How it may be shared</label>
      <select id="consent-channel" required value={fields.channel} disabled={busy} onChange={set('channel')}>
        <option value="">Select one</option>
        {Object.entries(channels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <div className="action-row">
        <button type="submit" className="primary-button" disabled={busy}>Send for approval</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}

function ToldFields({ fields, min, max, busy, onChange }: {
  fields: WithdrawalFields; min: string; max: string; busy: boolean; onChange: (fields: WithdrawalFields) => void;
}) {
  return <>
    <label htmlFor="consent-told">The family said so on</label>
    <input id="consent-told" type="date" required min={min} max={max} value={fields.toldOn} disabled={busy}
      onChange={event => onChange({ ...fields, toldOn: event.target.value })} />
    <label htmlFor="consent-source">Who told you, and how</label>
    <input id="consent-source" required minLength={3} maxLength={200} autoComplete="off" value={fields.source} disabled={busy}
      onChange={event => onChange({ ...fields, source: event.target.value })} />
  </>;
}

export function RefusalForm({ data, busy, onSubmit, onCancel }: {
  data: CaseConsents; busy: boolean; onSubmit: (fields: RefusalFields) => void; onCancel: () => void;
}) {
  const [serviceId, setServiceId] = useState('');
  const [purpose, setPurpose] = useState('');
  const [other, setOther] = useState('');
  const [told, setTold] = useState<WithdrawalFields>({ toldOn: '', source: '' });

  return <Panel title="Record a refusal">
    <form className="operational-form" onSubmit={event => {
      event.preventDefault();
      onSubmit({ serviceId, purpose: purpose === 'other' ? other.trim() : purpose, toldOn: told.toldOn, source: told.source.trim() });
    }}>
      <p>A refusal needs no form and counts at once.</p>
      <ServiceSelect data={data} value={serviceId} busy={busy} onChange={setServiceId} />
      <label htmlFor="refusal-purpose">What the family refused</label>
      <select id="refusal-purpose" required value={purpose} disabled={busy} onChange={event => setPurpose(event.target.value)}>
        <option value="">Select one</option>
        {Object.entries(consentPurposes).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
        <option value="other">Something else</option>
      </select>
      {purpose === 'other' && <>
        <label htmlFor="refusal-other">What exactly</label>
        <input id="refusal-other" required maxLength={200} autoComplete="off" value={other} disabled={busy} onChange={event => setOther(event.target.value)} />
      </>}
      <ToldFields fields={told} min={data.referralDate} max={data.today} busy={busy} onChange={setTold} />
      <div className="action-row">
        <button type="submit" className="primary-button" disabled={busy}>Record refusal</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}

export function WithdrawalForm({ item, today, busy, onSubmit, onCancel }: {
  item: ConsentItem; today: string; busy: boolean; onSubmit: (fields: WithdrawalFields) => void; onCancel: () => void;
}) {
  const [told, setTold] = useState<WithdrawalFields>({ toldOn: '', source: '' });
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ toldOn: told.toldOn, source: told.source.trim() });
  }}>
    <p>The consent stops counting at once. To use it again, the family has to sign a new one.</p>
    <ToldFields fields={told} min={item.signedOn} max={today} busy={busy} onChange={setTold} />
    <div className="action-row">
      <button type="submit" className="primary-button" disabled={busy}>Record withdrawal</button>
      <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
    </div>
  </form>;
}
