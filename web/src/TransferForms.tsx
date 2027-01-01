import { useState } from 'react';
import { permissionCovers } from './transition';
import type { DocumentCategory, PermissionCovers, Transfer } from './transition';
import { DateField, Submit } from './TransitionForms';

export interface PermissionContent { covers: PermissionCovers; signedOn: string; signedBy: string; note: string | null }
export interface TransferContent { sentOn: string; channel: string; documents: { name: string; category: DocumentCategory }[]; note: string | null }
export interface ReceiptContent { transferId: string; receivedOn: string; reference: string; documents: string[] }

const lines = (text: string) => text.split('\n').map(line => line.trim()).filter(line => line.length > 0);

export function PermissionForm({ earliest, today, busy, onSubmit }: {
  earliest: string; today: string; busy: boolean; onSubmit: (content: PermissionContent) => void;
}) {
  const [covers, setCovers] = useState<PermissionCovers | ''>('');
  const [on, setOn] = useState('');
  const [by, setBy] = useState('');
  const [note, setNote] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (covers) onSubmit({ covers, signedOn: on, signedBy: by.trim(), note: note.trim() || null });
  }}>
    <label htmlFor="permission-covers">The parent allowed sending</label>
    <select id="permission-covers" required value={covers} disabled={busy} onChange={e => setCovers(e.target.value as PermissionCovers)}>
      <option value="">Choose</option>
      {Object.entries(permissionCovers).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <DateField id="permission-on" label="Signed on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <label htmlFor="permission-by">Signed by</label>
    <input id="permission-by" required minLength={2} maxLength={200} autoComplete="off" value={by} disabled={busy} onChange={e => setBy(e.target.value)} />
    <label htmlFor="permission-note">Note (optional)</label>
    <input id="permission-note" minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
    <Submit label="Record the permission" busy={busy} />
  </form>;
}

export function TransferForm({ earliest, today, busy, onSubmit }: {
  earliest: string; today: string; busy: boolean; onSubmit: (content: TransferContent) => void;
}) {
  const [on, setOn] = useState('');
  const [channel, setChannel] = useState('');
  const [forms, setForms] = useState('');
  const [reports, setReports] = useState('');
  const [note, setNote] = useState('');
  const documents = [...lines(forms).map(name => ({ name, category: 'form' as const })),
    ...lines(reports).map(name => ({ name, category: 'evaluation_report' as const }))];
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (documents.length > 0) onSubmit({ sentOn: on, channel: channel.trim(), documents, note: note.trim() || null });
  }}>
    <DateField id="transfer-on" label="Sent on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <label htmlFor="transfer-channel">How it was sent</label>
    <input id="transfer-channel" required minLength={2} maxLength={200} autoComplete="off" value={channel} disabled={busy}
      onChange={e => setChannel(e.target.value)} />
    <label htmlFor="transfer-forms">Forms sent, one per line</label>
    <textarea id="transfer-forms" rows={4} value={forms} disabled={busy} onChange={e => setForms(e.target.value)} />
    <label htmlFor="transfer-reports">Evaluation reports sent, one per line</label>
    <textarea id="transfer-reports" rows={2} value={reports} disabled={busy} onChange={e => setReports(e.target.value)} />
    <label htmlFor="transfer-note">Note (optional)</label>
    <input id="transfer-note" minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
    <Submit label="Record the transfer" busy={busy || documents.length === 0} />
  </form>;
}

export function ReceiptForm({ transfer, today, busy, onSubmit }: {
  transfer: Transfer; today: string; busy: boolean; onSubmit: (content: ReceiptContent) => void;
}) {
  const [on, setOn] = useState('');
  const [reference, setReference] = useState('');
  const [listed, setListed] = useState<string[]>([]);
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (listed.length > 0) onSubmit({ transferId: transfer.id, receivedOn: on, reference: reference.trim(), documents: listed });
  }}>
    <DateField id="receipt-on" label="Received on" value={on} set={setOn} busy={busy} min={transfer.sentOn} max={today} />
    <label htmlFor="receipt-reference">Receipt reference</label>
    <input id="receipt-reference" required minLength={2} maxLength={200} autoComplete="off" value={reference} disabled={busy}
      onChange={e => setReference(e.target.value)} />
    <fieldset>
      <legend>Documents the receipt lists</legend>
      {transfer.documents.map((document, index) => <div key={document.name}>
        <input type="checkbox" id={`receipt-document-${index}`} checked={listed.includes(document.name)} disabled={busy}
          onChange={e => setListed(e.target.checked ? [...listed, document.name] : listed.filter(name => name !== document.name))} />
        <label htmlFor={`receipt-document-${index}`}>{document.name}</label>
      </div>)}
    </fieldset>
    <Submit label="Record the receipt" busy={busy || listed.length === 0} />
  </form>;
}
