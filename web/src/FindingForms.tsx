import { useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import { arrangements, choices, disciplines, dispositions, feasibilities, outcomes, support } from './findings';
import type { AccessPlan, Findings } from './findings';

interface FormProps<T> { busy: boolean; onSubmit: (content: T) => void }

export function TeamForm({ candidates, busy, onSubmit }: FormProps<{
  disciplines: string[]; members: { accountId: string; discipline: string; qualification: string }[]; finding: string;
}> & { candidates: Findings['candidates'] }) {
  const [required, setRequired] = useState<string[]>([]);
  const [members, setMembers] = useState<Record<string, { discipline: string; qualification: string }>>({});
  const [finding, setFinding] = useState('');
  const of = (accountId: string) => members[accountId] ?? { discipline: '', qualification: '' };
  const change = (accountId: string, part: Partial<{ discipline: string; qualification: string }>) =>
    setMembers(current => ({ ...current, [accountId]: { ...of(accountId), ...part } }));
  const chosen = candidates.filter(candidate => !candidate.problem && required.includes(of(candidate.accountId).discipline))
    .map(candidate => ({ accountId: candidate.accountId, discipline: of(candidate.accountId).discipline,
      qualification: of(candidate.accountId).qualification.trim() }));

  return <RecordForm id="team" busy={busy} finding={finding} setFinding={setFinding} submit="Record the team"
    onSubmit={() => onSubmit({ disciplines: required, members: chosen, finding: finding.trim() })}>
    <fieldset disabled={busy}>
      <legend>Disciplines that the plan requires</legend>
      {Object.entries(disciplines).map(([value, label]) => <label className="confirm-line" key={value}>
        <input type="checkbox" checked={required.includes(value)}
          onChange={event => setRequired(event.target.checked ? [...required, value] : required.filter(item => item !== value))} /> {label}</label>)}
    </fieldset>
    {candidates.length === 0 && <p role="alert">No evaluator is assigned to this case. An administrator can assign them.</p>}
    {candidates.map(({ accountId, problem }) => <fieldset key={accountId} disabled={busy}>
      <legend>{accountId}</legend>
      {problem ? <p className="muted">{problem === 'identity'
        ? 'Cannot be on the team yet. An administrator must verify their identity first.'
        : 'Cannot be on the team, because this is you with another account.'}</p> : <>
        <label htmlFor={`discipline-${accountId}`}>Discipline of {accountId}</label>
        <select id={`discipline-${accountId}`} value={required.includes(of(accountId).discipline) ? of(accountId).discipline : ''}
          onChange={event => change(accountId, { discipline: event.target.value })}>
          <option value="">Not on the team</option>
          {required.map(value => <option key={value} value={value}>{disciplines[value]}</option>)}
        </select>
        {required.includes(of(accountId).discipline) && <>
          <label htmlFor={`qualification-${accountId}`}>Where the plan shows the qualification of {accountId}</label>
          <input id={`qualification-${accountId}`} required maxLength={120} autoComplete="off" value={of(accountId).qualification}
            onChange={event => change(accountId, { qualification: event.target.value })} />
        </>}
      </>}
    </fieldset>)}
  </RecordForm>;
}

const emptyPlan: AccessPlan = {
  preferredLanguage: '', evaluationLanguage: '', languageReference: '', specialistStatus: '', specialistReference: '',
  interpreterStatus: '', interpreterReference: '', feasibilityStatus: '', feasibilityReference: ''
};

export function AccessForm({ busy, onSubmit }: FormProps<{ plan: AccessPlan; finding: string }>) {
  const [plan, setPlan] = useState(emptyPlan);
  const [finding, setFinding] = useState('');
  const set = (name: keyof AccessPlan) => (value: string) => setPlan(current => ({ ...current, [name]: value }));
  const needsPlace = (status: string) => ['confirmed', 'not_required', 'hold'].includes(status);
  const text = (name: keyof AccessPlan, label: string, required: boolean) =>
    <TextField id={`access-${name}`} label={label} value={plan[name]} required={required} maxLength={140} busy={busy} onChange={set(name)} />;

  return <RecordForm id="access" busy={busy} finding={finding} setFinding={setFinding} submit="Record language and access"
    onSubmit={() => onSubmit({
      plan: Object.fromEntries(Object.entries(plan).map(([name, value]) => [name, value.trim()])) as unknown as AccessPlan, finding: finding.trim()
    })}>
    {text('preferredLanguage', 'Language of the family', false)}
    {text('evaluationLanguage', 'Language of the evaluation', false)}
    {text('languageReference', 'Where the plan names the languages', plan.preferredLanguage !== '' || plan.evaluationLanguage !== '')}
    <SelectField id="access-interpreter" label="Is an interpreter needed?" choices={arrangements} value={plan.interpreterStatus} busy={busy}
      onChange={set('interpreterStatus')} />
    {text('interpreterReference', 'Where the plan covers the interpreter', needsPlace(plan.interpreterStatus))}
    <SelectField id="access-specialist" label="Is a specialist needed?" choices={arrangements} value={plan.specialistStatus} busy={busy}
      onChange={set('specialistStatus')} />
    {text('specialistReference', 'Where the plan covers the specialist', needsPlace(plan.specialistStatus))}
    <SelectField id="access-feasibility" label="Can the evaluation take place as planned?" choices={feasibilities} value={plan.feasibilityStatus}
      busy={busy} onChange={set('feasibilityStatus')} />
    {text('feasibilityReference', 'Where the plan shows this', needsPlace(plan.feasibilityStatus))}
  </RecordForm>;
}

export function FamilyChoiceForm({ busy, onSubmit }: FormProps<{ choice: string; finding: string }>) {
  const [choice, setChoice] = useState('');
  const [finding, setFinding] = useState('');
  return <RecordForm id="family-choice" busy={busy} finding={finding} setFinding={setFinding} submit="Record the family's choice"
    onSubmit={() => onSubmit({ choice, finding: finding.trim() })}>
    <SelectField id="family-choice" label="What the document shows" choices={choices} value={choice} busy={busy} onChange={setChoice} />
  </RecordForm>;
}

// One answer for each domain or source that is still missing. They are saved together.
export function ItemsForm({ id, missing, submit, busy, onSubmit }: FormProps<{
  name: string; disposition: string; finding: string; instrument?: string; unit?: string;
}[]> & { id: string; missing: [string, string][]; submit: string }) {
  const [entries, setEntries] = useState<Record<string, Record<string, string>>>({});
  const value = (name: string, part: string) => entries[name]?.[part] ?? '';
  const set = (name: string, part: string) => (text: string) =>
    setEntries(current => ({ ...current, [name]: { ...current[name], [part]: text } }));
  const isMeasured = (name: string) => name === 'measurement' && value(name, 'disposition') !== 'not_assessed';

  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit(missing.map(([name]) => ({
      name, disposition: value(name, 'disposition'), finding: value(name, 'finding').trim(),
      ...(isMeasured(name) ? { instrument: value(name, 'instrument').trim(), unit: value(name, 'unit').trim() } : {})
    })));
  }}>
    {missing.map(([name, label]) => <fieldset key={name} disabled={busy}>
      <legend>{label}</legend>
      <SelectField id={`${id}-${name}`} label={`${label}: what does the report show?`} choices={dispositions}
        value={value(name, 'disposition')} busy={busy} onChange={set(name, 'disposition')} />
      {isMeasured(name) && <>
        <TextField id={`${id}-${name}-instrument`} label="Instrument" value={value(name, 'instrument')} required maxLength={120} busy={busy}
          onChange={set(name, 'instrument')} />
        <TextField id={`${id}-${name}-unit`} label="Unit of the result" value={value(name, 'unit')} required maxLength={120} busy={busy}
          onChange={set(name, 'unit')} />
      </>}
      <TextField id={`${id}-${name}-finding`} label={`${label}: what you read`} value={value(name, 'finding')} required minLength={12}
        maxLength={500} busy={busy} onChange={set(name, 'finding')} />
    </fieldset>)}
    <Final />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>{submit}</button></div>
  </form>;
}

export function ConclusionForm({ busy, onSubmit }: FormProps<{ outcome: string; disposition: string; finding: string }>) {
  const [outcome, setOutcome] = useState('');
  const [disposition, setDisposition] = useState('');
  const [finding, setFinding] = useState('');
  const { not_concluded: _, ...supported } = support;
  const undecided = outcome === 'not_decided';
  return <RecordForm id="conclusion" busy={busy} finding={finding} setFinding={setFinding} submit="Record the conclusion"
    onSubmit={() => onSubmit({ outcome, disposition: undecided ? 'not_concluded' : disposition, finding: finding.trim() })}>
    <SelectField id="conclusion-outcome" label="What did the team conclude?" choices={outcomes} value={outcome} busy={busy} onChange={setOutcome} />
    {!undecided && <SelectField id="conclusion-support" label="Does the report support it?" choices={supported} value={disposition} busy={busy}
      onChange={setDisposition} />}
  </RecordForm>;
}

function RecordForm({ id, finding, setFinding, busy, submit, onSubmit, children }: {
  id: string; finding: string; setFinding: (value: string) => void; busy: boolean; submit: string; onSubmit: () => void; children: ReactNode;
}) {
  return <form className="operational-form" onSubmit={(event: FormEvent) => { event.preventDefault(); onSubmit(); }}>
    {children}
    <TextField id={`${id}-finding`} label="What you checked" value={finding} required minLength={12} maxLength={500} busy={busy} onChange={setFinding} />
    <Final />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>{submit}</button></div>
  </form>;
}

const Final = () => <p className="muted">Check it before you save. Later it can be changed only with a new version of the document.</p>;

function TextField({ id, label, value, required, minLength, maxLength, busy, onChange }: {
  id: string; label: string; value: string; required: boolean; minLength?: number; maxLength: number; busy: boolean; onChange: (value: string) => void;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} required={required} minLength={minLength} maxLength={maxLength} autoComplete="off" value={value} disabled={busy}
      onChange={event => onChange(event.target.value)} />
  </>;
}

function SelectField({ id, label, choices: options, value, busy, onChange }: {
  id: string; label: string; choices: Record<string, string>; value: string; busy: boolean; onChange: (value: string) => void;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <select id={id} required value={value} disabled={busy} onChange={event => onChange(event.target.value)}>
      <option value="">Select an answer</option>
      {Object.entries(options).map(([key, text]) => <option key={key} value={key}>{text}</option>)}
    </select>
  </>;
}
