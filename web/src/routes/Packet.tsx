import { useCallback, useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { originalName, size } from '../documents';
import { PacketFilingForm, PacketRequirementForm, PacketReviewForm } from '../PacketForms';
import { packetGroups, packetLabels, packetStatus } from '../packet';
import type { Packet as PacketData, PacketDocument, PacketItem, PacketKind } from '../packet';
import { ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const time = (value: string) => new Date(value).toLocaleString();
const versionStatus = { waiting: 'Waiting for a supervisor', verified: 'Verified', rejected: 'Not usable', replaced: 'Replaced by a newer version' };

export default function Packet() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => ['evaluator', 'coordinator', 'supervisor'].includes(role))
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Evaluator, coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/packet`;
  const [data, setData] = useState<PacketData | null>(null);
  const [filing, setFiling] = useState<PacketKind | null>(null);
  const { busy, error, notice, setError, clear, run, save } = useCaseSaves<PacketData>(root, session, onSessionExpired, saved => {
    setData(saved);
    setFiling(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<PacketData>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You do not have access to the evaluation packet of this case.'
        : 'The evaluation packet could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  function file(item: PacketItem, chosen: File) {
    const details = { kind: item.kind, previousId: item.documents.at(0)?.id ?? null };
    save('/documents', [chosen.name, chosen.size, chosen.lastModified, details], id => {
      const form = new FormData();
      form.append('details', JSON.stringify({ id, ...details }));
      form.append('file', chosen, 'document');
      return form;
    }, `${packetLabels[item.kind]}: filed. A supervisor must verify it.`);
  }

  const openOriginal = (document: PacketDocument) => void run(async () => {
    await downloadFile(`${root}/documents/${document.id}/original`, originalName(document, 'packet'));
    setData(await browserRequest<PacketData>(root));
  }, `The original was downloaded as ${originalName(document, 'packet')}. Open it from your downloads.`,
  'The original could not be opened. Try again.');

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const packet = data;

  function card(item: PacketItem) {
    const current = item.documents.at(0);
    const label = packetLabels[item.kind];
    return <article className="commitment-row" key={item.kind} data-packet-item={item.kind}>
      <h3>{label}</h3>
      <p><strong>{packetStatus(item)}</strong></p>
      {item.restricted && <p className="muted">An administrator can grant the Consent assignment on this case.</p>}
      {item.requirement && <p>{item.requirement.decision === 'required' ? 'Needed' : 'Not needed'}, decided by {item.requirement.by},
        {' '}{time(item.requirement.at)}: {item.requirement.reason}
        {!item.requirement.current && ' This must be decided again, because the checklist or the access of the supervisor changed.'}</p>}
      {item.requirement?.decision === 'not_applicable' && item.requirement.current && current && current.status !== 'rejected' &&
        <p role="alert">A document is filed, but a supervisor decided that none is needed. A supervisor must decide again.</p>}
      {current && <p>Filed by {current.filedBy}, {time(current.filedAt)}. {size(current.bytes)}.
        {current.review && ` ${current.review.decision === 'verified' ? 'Verified' : 'Rejected'} by ${current.review.by}: ${current.review.reason}`}</p>}
      {current?.status === 'verified' && !current.reviewerCurrent &&
        <p role="alert">The supervisor who verified it lost access to the case. An administrator can grant it again, or a new version is needed.</p>}
      <div className="action-row">
        {current && <button type="button" className="secondary-button" disabled={busy} aria-label={`Open original: ${label}`}
          onClick={() => openOriginal(current)}>Open original</button>}
        {item.canFile && filing !== item.kind && current?.status !== 'waiting' && <button type="button" className="secondary-button" disabled={busy}
          aria-label={`${current ? 'File a new version' : 'File'}: ${label}`} onClick={() => { clear(); setFiling(item.kind); }}>
          {current ? 'File a new version' : 'File'}</button>}
      </div>
      {filing === item.kind && <PacketFilingForm item={item} busy={busy} onSubmit={chosen => file(item, chosen)} onCancel={() => setFiling(null)} />}
      {current?.canReview && <PacketReviewForm key={current.id} item={item} document={current} busy={busy}
        onSubmit={(decision, reason) => save(`/documents/${current.id}/reviews`, [decision, reason], () => ({ decision, reason }),
          `${label}: your decision was recorded.`)} />}
      {item.canSetRequirement && <Folded folded={item.requirement?.current ?? false} summary="Change whether it is needed">
        <PacketRequirementForm key={item.requirement?.version ?? 0} item={item} checklistOpened={packet.checklistOpenedByMe} busy={busy}
          onSubmit={(decision, reason) => {
            const fields = { kind: item.kind, version: item.requirement?.version ?? 0, checklistId: packet.checklistId, decision, reason };
            save('/requirements', fields, id => ({ id, ...fields }), `${label}: your decision was recorded.`);
          }} />
      </Folded>}
      {item.documents.length > 0 && <details>
        <summary>History</summary>
        <ul>{item.documents.map(document => <li key={document.id}>
          {versionStatus[document.status]}. Filed by {document.filedBy}, {time(document.filedAt)}.
          {document.review && ` ${document.review.decision === 'verified' ? 'Verified' : 'Rejected'} by ${document.review.by}, ${time(document.review.at)}: ${document.review.reason}`}
          {document.openings.length > 0 && <ul>{document.openings.map(opening =>
            <li key={opening.id}>Opened by {opening.by}, {time(opening.at)}</li>)}</ul>}
        </li>)}</ul>
      </details>}
    </article>;
  }

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {packet.files && <> / {session.roles.includes('evaluator')
        ? <Link to={`/cases/${encodeURIComponent(caseId)}/evaluation`}>Evaluation</Link>
        : <Link to={`/cases/${encodeURIComponent(caseId)}/coordinator`}>Case</Link>}</>}
      {' '}/ Evaluation packet</p>
    <PageHeading eyebrow={packet.caseId} title={`Evaluation packet of ${packet.childName}`}
      description="An evaluator or the coordinator files each document. A supervisor opens it and decides. EISC sends nothing and decides nothing about the child."
      actions={<>
        {session.roles.some(role => role === 'evaluator' || role === 'supervisor') && <Link className="secondary-button"
          to={`/cases/${encodeURIComponent(caseId)}/findings`}>Team and findings</Link>}
        <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId)}/visits`}>Visits and reports</Link>
        <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId)}/submission`}>Submission and delivery</Link>
      </>} />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!packet.isOpen && <p className="muted">This case is closed. Its packet can be read and not changed.</p>}

    {packetGroups.map(group => <Panel title={group.title} key={group.title}>
      <p className="muted">{group.help}</p>
      {packet.items.filter(item => group.kinds.includes(item.kind)).map(item => card(item))}
    </Panel>)}
  </>;
}

// The first decision is in view. Changing one is rare, so it stays folded.
function Folded({ folded, summary, children }: { folded: boolean; summary: string; children: ReactNode }) {
  return folded ? <details><summary>{summary}</summary>{children}</details> : <>{children}</>;
}
