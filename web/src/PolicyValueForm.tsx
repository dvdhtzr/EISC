import { useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import { Panel } from './WorkspaceComponents';
import { activityTitle, basisLabels, channelLabels, describe, disciplineLabels, kindLabels, modeLabels,
  modifierActivityLabels, modifierModeLabels, newBirths, newUnits, newVisitRate, startingValues, toDraft, toValue }
  from './policyValues';
import type { Activity, Basis, BirthBand, Draft, Rule, UnitBand, VisitRate } from './policyValues';

export interface ProposalFields {
  activity: Activity;
  source: string;
  section: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  basis: Basis;
  value: Record<string, unknown>;
}

export default function PolicyValueForm({ activity, current, today, busy, onSubmit, onCancel }: {
  activity: Activity;
  current: Rule | null;
  today: string;
  busy: boolean;
  onSubmit: (fields: ProposalFields) => void;
  onCancel: () => void;
}) {
  const [draft, setDraft] = useState<Draft>(() => toDraft(current?.value ?? startingValues[activity]));
  const [terms, setTerms] = useState({ source: '', section: '', from: '', to: '', basis: '' });
  const change = (part: Partial<Draft>) => setDraft(value => ({ ...value, ...part }));

  function submit(event: FormEvent) {
    event.preventDefault();
    onSubmit({
      activity, source: terms.source.trim(), section: terms.section.trim(), effectiveFrom: terms.from,
      effectiveTo: terms.to || null, basis: terms.basis as Basis, value: toValue(activity, draft)
    });
  }

  const entry = (name: keyof typeof terms, label: string, control: Record<string, unknown> = {}) =>
    <div><label htmlFor={`policy-${name}`}>{label}</label>
      <input id={`policy-${name}`} required value={terms[name]} autoComplete="off" {...control}
        onChange={event => setTerms({ ...terms, [name]: event.target.value })} /></div>;

  return <Panel title={`Propose: ${activityTitle(activity)}`}>
    {current && <p>Version {current.version} now: {describe(activity, current.value).join(' ')}</p>}
    <form className="operational-form" onSubmit={submit}>
      <fieldset disabled={busy}>
        <legend>Value</legend>
        <ValueFields activity={activity} draft={draft} change={change} fixedSystem={current !== null} />
      </fieldset>
      <fieldset disabled={busy}>
        <legend>Where it comes from and when it applies</legend>
        <div className="form-columns">
          {entry('source', 'Source document', { maxLength: 200 })}
          {entry('section', 'Page or section', { maxLength: 200 })}
          {entry('from', 'Applies from', { type: 'date' })}
          {entry('to', 'Applies until (optional)', { type: 'date', required: false, min: terms.from })}
          <div><label htmlFor="policy-basis">Kind of value</label>
            <select id="policy-basis" required value={terms.basis}
              onChange={event => setTerms({ ...terms, basis: event.target.value })}>
              <option value="">Choose</option>
              {Object.entries(basisLabels).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
            </select></div>
        </div>
        {terms.to && current && <p className="muted">After the end date, an earlier version applies again if it runs longer.</p>}
        {terms.from && terms.from <= today && <p className="muted">
          This starts today or earlier. Amounts and deadlines that are already recorded do not change. A billing line
          that is not yet submitted is held if this value replaces the one it was calculated with.</p>}
      </fieldset>
      <p className="muted">Nothing changes until a supervisor who is another person approves it.</p>
      <div className="action-row">
        <button type="submit" className="primary-button" disabled={busy}>Send for approval</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}

function ValueFields({ activity, draft, change, fixedSystem }: {
  activity: Activity;
  draft: Draft;
  change: (part: Partial<Draft>) => void;
  fixedSystem: boolean;
}) {
  const number = (id: string, label: string, value: string, set: (value: string) => void,
    control: Record<string, unknown> = {}) =>
    <div><label htmlFor={id}>{label}</label>
      <input id={id} type="number" min={0} step={1} required value={value} {...control}
        onChange={event => set(event.target.value)} /></div>;

  switch (activity) {
    case 'referral_day_45':
      return <p>45 calendar days, counting the referral date as day 1. EISC always uses this number.
        Only its source and dates can change.</p>;

    case 'transition':
      return <>
        <div className="form-columns">
          {number('policy-late-referral', 'Late referral: days before the third birthday', draft.lateReferral,
            lateReferral => change({ lateReferral }), { min: 1, max: 1096 })}
          {number('policy-late-eligibility', 'Late eligibility: days before it (optional)', draft.lateEligibility,
            lateEligibility => change({ lateEligibility }), { min: 1, max: 1096, required: false })}
        </div>
        <Rows label="Birth dates" rows={draft.births} create={newBirths} onChange={births => change({ births })}
          fields={(band: BirthBand, index, set) => ([
            ['birth_start', 'Born from'], ['birth_end', 'Born until'],
            ['eligibility_start', 'Eligible from'], ['eligibility_end', 'Eligible until']
          ] as const).map(([name, label]) => <div key={name}>
            <label htmlFor={`policy-${name}-${index}`}>{label}</label>
            <input id={`policy-${name}-${index}`} type="date" required value={band[name]}
              onChange={event => set({ ...band, [name]: event.target.value })} /></div>)} />
      </>;

    case 'service_coordination_billing':
      return <>
        <Choices legend="Activities that count" labels={kindLabels} chosen={draft.kinds}
          onChange={kinds => change({ kinds })} />
        <Choices legend="Ways of contact that count" labels={channelLabels} chosen={draft.channels}
          onChange={channels => change({ channels })} />
        <Rows label="Minutes" rows={draft.units} create={newUnits} onChange={units => change({ units })}
          fields={(band: UnitBand, index, set) => ([
            ['minimumMinutes', 'From minutes'], ['maximumMinutes', 'To minutes'], ['units', 'Units']
          ] as const).map(([name, label]) => <div key={name}>
            {number(`policy-${name}-${index}`, label, band[name], value => set({ ...band, [name]: value }))}</div>)} />
        <Check label="Split time at midnight" checked={draft.midnight} onChange={midnight => change({ midnight })} />
      </>;

    case 'claim_filing_limit':
      return <div className="form-columns">
        {number('policy-days', 'Days after the service day', draft.days, days => change({ days }), { min: 1, max: 3660 })}
        {number('policy-relief-days', 'Days after the acknowledgment of relief', draft.reliefDays,
          reliefDays => change({ reliefDays }), { min: 1, max: 3660 })}
      </div>;

    case 'exposure_reporting':
      return <>
        {number('policy-days', 'Days to report an exposure after it is discovered', draft.days, days => change({ days }), { min: 1, max: 30 })}
        <p className="muted">NYC expects the report within one week.</p>
      </>;

    case 'record_retention':
      return <>
        <div className="form-columns">
          {number('policy-case-years', 'Years to keep case records', draft.caseYears, caseYears => change({ caseYears }), { min: 6, max: 100 })}
          {number('policy-billing-years', 'Years to keep billing records', draft.billingYears,
            billingYears => change({ billingYears }), { min: 6, max: 100 })}
        </div>
        <label htmlFor="policy-custodian">Who keeps the records</label>
        <input id="policy-custodian" required maxLength={200} value={draft.custodian} autoComplete="off"
          onChange={event => change({ custodian: event.target.value })} />
        <p className="muted">Counted from the last service day. New York requires at least six years.</p>
      </>;

    case 'service_coordination_rate':
      return number('policy-amount', 'Dollars for each unit', draft.amount, amount => change({ amount }),
        { step: 0.01, max: 100000 });

    case 'evaluation_rate':
      return <div className="form-columns">
        {number('policy-core-amount', 'Dollars for a core evaluation', draft.coreAmount,
          coreAmount => change({ coreAmount }), { step: 0.01, min: 0.01, max: 100000 })}
        {number('policy-supplemental-amount', 'Dollars for a supplemental evaluation', draft.supplementalAmount,
          supplementalAmount => change({ supplementalAmount }), { step: 0.01, min: 0.01, max: 100000 })}
      </div>;

    case 'direct_service_rate':
      return <Rows label="Visit rate" rows={draft.visits} create={newVisitRate} onChange={visits => change({ visits })}
        fields={(rate: VisitRate, index, set) => <>
          <Select id={`policy-discipline-${index}`} label="Service" labels={disciplineLabels} value={rate.discipline}
            onChange={discipline => set({ ...rate, discipline })} />
          <Select id={`policy-mode-${index}`} label="Delivered" labels={modeLabels} value={rate.mode}
            onChange={mode => set({ ...rate, mode })} />
          {number(`policy-visit-amount-${index}`, 'Dollars for each visit', rate.amount,
            amount => set({ ...rate, amount }), { step: 0.01, min: 0.01, max: 100000 })}
          <Check label="Needs a caregiver log" checked={rate.caregiverLog}
            onChange={caregiverLog => set({ ...rate, caregiverLog })} />
        </>} />;

    case 'rate_modifier':
      return <>
        <div className="form-columns">
          {number('policy-percent', 'Percent added', draft.percent, percent => change({ percent }),
            { step: 0.01, min: 0.01, max: 25 })}
          <div><label htmlFor="policy-zip-codes">Residential ZIP codes, separated by commas</label>
            <input id="policy-zip-codes" required maxLength={4000} value={draft.zipCodes} autoComplete="off"
              pattern="\s*\d{5}(\s*[,\s]\s*\d{5})*\s*"
              onChange={event => change({ zipCodes: event.target.value })} /></div>
        </div>
        <Choices legend="Activities it applies to (never service coordination)" labels={modifierActivityLabels}
          chosen={draft.modifierActivities} onChange={modifierActivities => change({ modifierActivities })} />
        <Choices legend="Delivered in person (never telehealth)" labels={modifierModeLabels}
          chosen={draft.modifierModes} onChange={modifierModes => change({ modifierModes })} />
      </>;

    case 'papone_external_signing':
      return <>
        <label htmlFor="policy-system">Signing system, exactly as recorded with a signature</label>
        <input id="policy-system" required maxLength={200} value={draft.system} readOnly={fixedSystem}
          onChange={event => change({ system: event.target.value })} />
        <Check label="Signatures from this system are approved" checked={draft.approved}
          onChange={approved => change({ approved })} />
      </>;

    default:
      return <>
        {number('policy-days', 'Calendar days', draft.days, days => change({ days }), { min: 1, max: 3660 })}
        <Check label="Count the starting date as day 1" checked={draft.inclusive}
          onChange={inclusive => change({ inclusive })} />
      </>;
  }
}

function Check({ label, checked, onChange }: {
  label: string; checked: boolean; onChange: (checked: boolean) => void;
}) {
  return <label className="confirm-line">
    <input type="checkbox" checked={checked} onChange={event => onChange(event.target.checked)} />{label}</label>;
}

function Select({ id, label, labels, value, onChange }: {
  id: string; label: string; labels: Record<string, string>; value: string; onChange: (value: string) => void;
}) {
  return <div><label htmlFor={id}>{label}</label>
    <select id={id} required value={value} onChange={event => onChange(event.target.value)}>
      <option value="">Choose</option>
      {Object.entries(labels).map(([key, text]) => <option key={key} value={key}>{text}</option>)}
    </select></div>;
}

function Choices({ legend, labels, chosen, onChange }: {
  legend: string; labels: Record<string, string>; chosen: string[]; onChange: (chosen: string[]) => void;
}) {
  return <fieldset>
    <legend>{legend}</legend>
    <div className="form-columns">{Object.entries(labels).map(([key, label]) =>
      <Check key={key} label={label} checked={chosen.includes(key)} onChange={checked =>
        onChange(checked ? [...chosen, key] : chosen.filter(item => item !== key))} />)}</div>
  </fieldset>;
}

function Rows<T>({ label, rows, create, onChange, fields }: {
  label: string;
  rows: T[];
  create: () => T;
  onChange: (rows: T[]) => void;
  fields: (row: T, index: number, set: (row: T) => void) => ReactNode;
}) {
  return <>
    {rows.map((row, index) => <fieldset key={index}>
      <legend>{label} {index + 1}</legend>
      <div className="form-columns">{fields(row, index, next =>
        onChange(rows.map((item, position) => position === index ? next : item)))}</div>
      {rows.length > 1 && <button type="button" className="link-button"
        onClick={() => onChange(rows.filter((_, position) => position !== index))}>
        Remove {label.toLowerCase()} {index + 1}</button>}
    </fieldset>)}
    <button type="button" className="secondary-button" onClick={() => onChange([...rows, create()])}>
      Add {label.toLowerCase()}</button>
  </>;
}
