import { useState } from 'react';
import { maximumBytes } from './documents';
import { packetLabels } from './packet';
import type { PacketDocument, PacketItem } from './packet';

export function PacketFilingForm({ item, busy, onSubmit, onCancel }: {
  item: PacketItem; busy: boolean; onSubmit: (file: File) => void; onCancel: () => void;
}) {
  const [file, setFile] = useState<File | null>(null);
  const tooLarge = file !== null && file.size > maximumBytes;
  const field = `file-${item.kind}`;

  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (file && !tooLarge) onSubmit(file);
  }}>
    <label htmlFor={field}>{packetLabels[item.kind]}: file</label>
    <input id={field} type="file" required accept="application/pdf,image/png,image/jpeg" disabled={busy}
      aria-describedby={`${field}-help`} onChange={event => setFile(event.target.files?.[0] ?? null)} />
    <p className="muted" id={`${field}-help`}>PDF, PNG or JPEG, up to 16 MB.
      {item.documents.length > 0 && ' It replaces the current version and needs its own review.'}</p>
    {tooLarge && <p className="error-message" role="alert">This file is larger than 16 MB. Choose a smaller one.</p>}
    <div className="action-row">
      <button type="submit" className="primary-button" disabled={busy}>File document</button>
      <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
    </div>
  </form>;
}

function ChoiceForm<T extends string>({ id, question, choices, reasonLabel, blocked, busy, submit, onSubmit }: {
  id: string; question: string; choices: [T, string][]; reasonLabel: string; blocked: string | null; busy: boolean;
  submit: string; onSubmit: (choice: T, reason: string) => void;
}) {
  const [choice, setChoice] = useState<T | ''>('');
  const [reason, setReason] = useState('');
  const disabled = busy || blocked !== null;

  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (choice) onSubmit(choice, reason.trim());
  }}>
    {blocked && <p className="muted">{blocked}</p>}
    <label htmlFor={`${id}-choice`}>{question}</label>
    <select id={`${id}-choice`} required value={choice} disabled={disabled}
      onChange={event => setChoice(choices.find(([value]) => value === event.target.value)?.[0] ?? '')}>
      <option value="">Select an answer</option>
      {choices.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <label htmlFor={`${id}-reason`}>{reasonLabel}</label>
    <input id={`${id}-reason`} required minLength={12} maxLength={500} autoComplete="off" value={reason} disabled={disabled}
      onChange={event => setReason(event.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={disabled}>{submit}</button></div>
  </form>;
}

export function PacketReviewForm({ item, document, busy, onSubmit }: {
  item: PacketItem; document: PacketDocument; busy: boolean; onSubmit: (decision: 'verified' | 'rejected', reason: string) => void;
}) {
  return <ChoiceForm id={`review-${document.id}`} busy={busy} submit="Record decision" onSubmit={onSubmit}
    question={`Is this the right document: ${packetLabels[item.kind].toLowerCase()}?`} reasonLabel="What you checked"
    choices={[['verified', 'Yes, verify it'], ['rejected', 'No, it is not usable']]}
    blocked={document.openedByMe ? null : 'Open the original before you decide.'} />;
}

export function PacketRequirementForm({ item, checklistOpened, busy, onSubmit }: {
  item: PacketItem; checklistOpened: boolean; busy: boolean;
  onSubmit: (decision: 'required' | 'not_applicable', reason: string) => void;
}) {
  return <ChoiceForm id={`need-${item.kind}`} busy={busy} submit="Record whether it is needed" onSubmit={onSubmit}
    question={`${packetLabels[item.kind]}: is it needed?`} reasonLabel="Why, according to the checklist"
    choices={[['required', 'Yes, it is needed'], ['not_applicable', 'No, it does not apply']]}
    blocked={checklistOpened ? null : 'Open the submission checklist first.'} />;
}
