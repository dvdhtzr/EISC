import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { humanize } from '../queue';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Export = {
  exportId: string; purpose: string | null; recipient: string | null; preparedBy: string;
  createdAt: string; recordCount: number | null; retainUntil: string; legalHold: boolean;
  released: boolean; available: boolean; hasIndex: boolean;
  releases: { action: string; actorId: string; at: string }[];
};
type ExportRecord = { section: string; id: string; record: Record<string, unknown> };
type Packet = {
  manifest: {
    exportId: string; purpose: string; recipient: string; preparedBy: string; createdAt: string;
    recordCount: number; manifestSha256: string;
    files: { name: string; bytes: number; records: number; sha256: string }[];
    sections: { name: string; records: number }[];
    gaps: { code: string; detail: string; items: string[] }[];
  };
  records: ExportRecord[];
};

const purposes: Record<string, string> = {
  payer_audit: 'Payer audit',
  program_monitoring: 'Program monitoring',
  internal_review: 'Internal review',
  parent_inspection: 'Parent inspection',
  legal_request: 'Legal request'
};
const uses: Record<string, string> = {
  audit_export_opened: 'Opened',
  audit_export_packet_downloaded: 'Complete packet downloaded',
  audit_export_index_downloaded: 'PDF downloaded',
  audit_export_records_downloaded: 'Data file downloaded',
  audit_export_manifest_downloaded: 'Manifest downloaded'
};
const problems: Record<string, string> = {
  export_storage_unavailable: 'Exports are not available, because this installation has no document storage.',
  invalid_export_request: 'Not prepared. Choose a purpose and name the recipient on one line.',
  export_integrity_blocked: 'Blocked. The stored export does not match its recorded hashes. Do not release it; tell your administrator.',
  export_request_conflict: 'Not prepared. This request was already used with other details. Try again.',
  export_exposed: 'Blocked. An exposure of this export is open. It cannot be opened or downloaded until a supervisor closes the exposure.'
};
const downloads = {
  packet: ['Download packet (ZIP)', '.zip'],
  index: ['Download PDF', '-index.pdf'],
  records: ['Download data file', '-records.ndjson'],
  manifest: ['Download manifest', '-manifest.json']
} as const;
type Download = keyof typeof downloads;
const pageSize = 50;
const purposeLabel = (value: string | null) => value ? purposes[value] ?? humanize(value) : 'Not recorded';
const when = (value: string) => new Date(value).toLocaleString();

export default function CaseExports() {
  const { caseId = '' } = useParams();
  const { session, onSessionExpired } = useOutletContext<{
    session: Session; onSessionExpired: () => void;
  }>();
  return session.roles.includes('supervisor')
    ? <ExportWorkspace key={caseId} caseId={caseId} session={session} onSessionExpired={onSessionExpired} />
    : <ErrorState message="Supervisor access required." />;
}

function ExportWorkspace({ caseId, session, onSessionExpired }: {
  caseId: string; session: Session; onSessionExpired: () => void;
}) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/exports`;
  const [exports, setExports] = useState<Export[] | null>(null);
  const [packet, setPacket] = useState<Packet | null>(null);
  const [purpose, setPurpose] = useState('');
  const [recipient, setRecipient] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  // Kept until the server answers, so that a retry cannot prepare a second export.
  const retained = useRef<{ target: string; id: string } | null>(null);
  const opened = useRef<HTMLDivElement>(null);

  const fail = useCallback((failure: unknown, uncertain: string) => {
    const status = failure instanceof ApiError ? failure.status : 0;
    if (status === 401) { onSessionExpired(); return; }
    if (status === 403) { setExports(null); setPacket(null); }
    setError(status === 403
      ? 'You do not have the reviewer export assignment for this case. An administrator can grant it.'
      : (failure instanceof ApiError && failure.code && problems[failure.code]) || uncertain);
  }, [onSessionExpired]);

  const load = useCallback(async () => {
    setExports((await browserRequest<{ exports: Export[] }>(root)).exports);
  }, [root]);

  const reload = useCallback(() => {
    setError('');
    load().catch(failure => fail(failure, 'Unable to load the exports of this case.'));
  }, [load, fail]);

  useEffect(reload, [reload]);
  useEffect(() => { if (packet) opened.current?.focus(); }, [packet]);

  async function run(work: () => Promise<string>, uncertain: string) {
    if (busy) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const done = await work();
      setNotice(done);
      await load();
    } catch (failure) {
      fail(failure, uncertain);
    } finally {
      setBusy(false);
    }
  }

  function prepare(event: FormEvent) {
    event.preventDefault();
    const target = JSON.stringify([purpose, recipient.trim()]);
    if (retained.current?.target !== target)
      retained.current = { target, id: crypto.randomUUID().replaceAll('-', '') };
    const id = retained.current.id;
    void run(async () => {
      try {
        await browserRequest(root, {
          method: 'POST', csrf: session.csrfToken, body: { id, purpose, recipient: recipient.trim() }
        });
      } catch (failure) {
        if (failure instanceof ApiError && [400, 403, 409].includes(failure.status)) retained.current = null;
        throw failure;
      }
      retained.current = null;
      setPurpose('');
      setRecipient('');
      return 'Export prepared. Open it to check it before you release it.';
    }, 'The outcome is uncertain. Try again without changing the purpose or the recipient; it will not be prepared twice.');
  }

  const open = (id: string) => void run(async () => {
    setPacket(null);
    setPacket(await browserRequest<Packet>(`${root}/${id}`));
    return '';
  }, 'Unable to open this export.');

  const download = (id: string, file: Download) => void run(async () => {
    const name = `EISC-export-${id.slice(0, 12)}${downloads[file][1]}`;
    await downloadFile(`${root}/${id}/files/${file}`, name);
    return `Downloaded ${name}.`;
  }, 'Unable to download this file.');

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / <Link
      to={`/cases/${encodeURIComponent(caseId)}/inspections`}>Inspection requests of this case</Link></p>
    <PageHeading eyebrow="REVIEWER EXPORT" title={`Exports of case ${caseId}`}
      description="Prepare the complete record of this case for an authorized reviewer. Every opening and download is recorded." />

    {error && <ErrorState message={error} retry={exports ? undefined : reload} />}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!exports && !error && <LoadingState message="Loading exports..." />}

    {exports && <>
      <Panel title="Prepare an export">
        <form className="operational-form" onSubmit={prepare}>
          <label htmlFor="export-purpose">Purpose of the release</label>
          <select id="export-purpose" required value={purpose} disabled={busy}
            onChange={event => setPurpose(event.target.value)}>
            <option value="">Select a purpose</option>
            {Object.entries(purposes).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
          </select>
          <label htmlFor="export-recipient">Recipient</label>
          <input id="export-recipient" required maxLength={200} value={recipient} disabled={busy}
            aria-describedby="export-recipient-help" onChange={event => setRecipient(event.target.value)} />
          <p className="muted" id="export-recipient-help">
            The person or organization that will receive it. Do not enter the child&apos;s name.</p>
          <div className="action-row">
            <button type="submit" className="primary-button" disabled={busy || !purpose || !recipient.trim()}>Prepare export</button>
          </div>
        </form>
      </Panel>

      <Panel title="Prepared exports">
        {exports.length === 0 && <EmptyState message="No export of this case has been prepared." />}
        {exports.map(item => <section className="commitment-row" key={item.exportId} data-export-id={item.exportId}>
          <h3>{purposeLabel(item.purpose)} for {item.recipient ?? 'a recipient that was not recorded'}</h3>
          <p>Prepared {when(item.createdAt)} by {item.preparedBy}
            {item.recordCount !== null && ` · ${item.recordCount} records`} · keep until {when(item.retainUntil)}
            {item.legalHold && ' · legal hold'}</p>
          {item.available
            ? <div className="action-row">
                <button className="primary-button" disabled={busy} onClick={() => open(item.exportId)}>Open</button>
                {(Object.keys(downloads) as Download[]).filter(file => file !== 'index' || item.hasIndex)
                  .map(file => <button key={file} className="secondary-button" disabled={busy}
                    onClick={() => download(item.exportId, file)}>{downloads[file][0]}</button>)}
              </div>
            : <p className="muted">Prepared by an earlier version, without a purpose or a complete record.
                Prepare a new export instead.</p>}
          <details>
            <summary>Release history ({item.releases.length})</summary>
            {item.releases.length === 0 ? <p>Not opened or downloaded yet.</p>
              : <ul>{item.releases.map((use, index) =>
                  <li key={index}>{uses[use.action] ?? humanize(use.action)} by {use.actorId}, {when(use.at)}</li>)}</ul>}
          </details>
        </section>)}
      </Panel>
    </>}

    {packet && <div ref={opened} tabIndex={-1} aria-label="Opened export">
      <PacketView key={packet.manifest.exportId} packet={packet} onClose={() => setPacket(null)} />
    </div>}
  </>;
}

function PacketView({ packet: { manifest, records }, onClose }: { packet: Packet; onClose: () => void }) {
  const [section, setSection] = useState(manifest.sections.find(item => item.records > 0)?.name ?? '');
  const [shown, setShown] = useState(pageSize);
  const current = records.filter(item => item.section === section);

  return <>
    <Panel title="Opened export">
      <p>{purposeLabel(manifest.purpose)} for {manifest.recipient}. Prepared {when(manifest.createdAt)} by {manifest.preparedBy}.
        {' '}{manifest.recordCount} records.</p>
      <p>Every file matches its hash in the manifest.</p>
      <details>
        <summary>File hashes</summary>
        {manifest.files.map(file => <p key={file.name} className="export-hash">
          <strong>{file.name}</strong> ({file.bytes} bytes): <code>{file.sha256}</code></p>)}
        <p className="export-hash"><strong>Manifest</strong>: <code>{manifest.manifestSha256}</code></p>
      </details>
      <div className="action-row">
        <button className="secondary-button" onClick={onClose}>Close export</button>
      </div>
    </Panel>

    <Panel title={`Gaps (${manifest.gaps.length})`}>
      {manifest.gaps.length === 0 ? <p>No gaps were found.</p>
        : manifest.gaps.map(gap => <section className="commitment-row" key={gap.code}>
          <h3>{humanize(gap.code).replace('pdf', 'PDF')}</h3>
          <p>{gap.detail}</p>
          {gap.items.length > 0 && <details>
            <summary>Show list ({gap.items.length})</summary>
            <ul className="export-hash">{gap.items.map(item => <li key={item}>{item}</li>)}</ul>
          </details>}
        </section>)}
    </Panel>

    <Panel title="Records">
      <div className="operational-form">
        <label htmlFor="export-section">Section</label>
        <select id="export-section" value={section}
          onChange={event => { setSection(event.target.value); setShown(pageSize); }}>
          {manifest.sections.map(item => <option key={item.name} value={item.name}>
            {humanize(item.name)} ({item.records})</option>)}
        </select>
      </div>
      {current.length === 0 && <EmptyState message="This section has no records." />}
      {current.slice(0, shown).map(item => <details key={item.id} className="export-record">
        <summary>{item.id}</summary>
        <dl>{Object.entries(item.record).map(([name, value]) => <div key={name}>
          <dt>{humanize(name)}</dt>
          <dd>{value === null ? 'Not recorded'
            : typeof value === 'object' ? <pre>{JSON.stringify(value, null, 2)}</pre> : String(value)}</dd>
        </div>)}</dl>
      </details>)}
      {current.length > shown && <div className="action-row">
        <button className="secondary-button" onClick={() => setShown(shown + pageSize)}>
          Show more ({current.length - shown} left)</button>
      </div>}
    </Panel>
  </>;
}
