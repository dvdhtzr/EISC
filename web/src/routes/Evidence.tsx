import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { originalName } from '../documents';
import { evidenceKey, evidenceStatus, evidenceTitle, groups } from '../evidence';
import type { AuthorityEntries, AuthorityTarget, CaseEvidence, EvidenceDocument, EvidenceEntries, EvidenceItem, EvidenceTarget } from '../evidence';
import { DecisionMakers } from '../DecisionMakers';
import type { AuthorityScope } from '../DecisionMakers';
import { EvidenceFactsList, EvidenceForm } from '../EvidenceForm';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const time = (value: string) => new Date(value).toLocaleString();
const address = (item: EvidenceItem) => `/evidence/${item.area}/${encodeURIComponent(item.subject)}`;

export default function Evidence() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.includes('supervisor')
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}`;
  const documentsPath = `/cases/${encodeURIComponent(caseId)}/documents`;
  const [data, setData] = useState<CaseEvidence | null>(null);
  const [open, setOpen] = useState<{ key: string; target: EvidenceTarget } | null>(null);
  const [authority, setAuthority] = useState<{ scope: AuthorityScope; target: AuthorityTarget } | null>(null);
  const { busy, error, notice, setError, clear, run, save } = useCaseSaves<CaseEvidence>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
    setAuthority(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<CaseEvidence>(`${root}/evidence`));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You cannot review the evidence of this case. It needs an assigned supervisor who does not coordinate the case.'
        : 'The evidence could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  // The list is read again too, so that the review starts from current facts.
  const review = (item: EvidenceItem) => void run(async () => {
    const detail = item.detail ? `?detail=${encodeURIComponent(item.detail)}` : '';
    const target = await browserRequest<EvidenceTarget>(root + address(item) + detail);
    setData(await browserRequest<CaseEvidence>(`${root}/evidence`));
    setAuthority(null);
    setOpen({ key: evidenceKey(item), target });
  }, '', 'The review could not be opened. Try again.');

  const reviewAuthority = ({ personId, serviceId, purpose }: AuthorityScope) => void run(async () => {
    const target = await browserRequest<AuthorityTarget>(`${root}/evidence/decision-makers/${encodeURIComponent(personId)
      }?service=${encodeURIComponent(serviceId)}&purpose=${encodeURIComponent(purpose)}`);
    setData(await browserRequest<CaseEvidence>(`${root}/evidence`));
    setOpen(null);
    setAuthority({ scope: { personId, serviceId, purpose }, target });
  }, '', 'The review could not be opened. Try again.');

  const openOriginal = (document: EvidenceDocument) => void run(async () => {
    await downloadFile(`${root}/documents/${document.id}/original`, originalName(document));
    setData(await browserRequest<CaseEvidence>(`${root}/evidence`));
  }, `The original was downloaded as ${originalName(document)}. Open it from your downloads.`, 'The original could not be opened. Try again.');

  function decide(item: EvidenceItem, target: EvidenceTarget, document: EvidenceDocument, entries: EvidenceEntries) {
    const content = { detail: item.detail, targetHash: target.targetHash, reviewVersion: target.reviewVersion,
      documentId: document.id, documentState: document.state, ...entries };
    save(`${address(item)}/reviews`, content, id => ({ id, ...content }), `${evidenceTitle(item)}: your decision was recorded.`);
  }

  function decideAuthority(scope: AuthorityScope, name: string, document: EvidenceDocument, entries: AuthorityEntries) {
    const content = { serviceId: scope.serviceId, purpose: scope.purpose, targetHash: authority?.target.targetHash,
      reviewVersion: authority?.target.reviewVersion, documentId: document.id, documentState: document.state, ...entries };
    save(`/evidence/decision-makers/${encodeURIComponent(scope.personId)}/reviews`, content, id => ({ id, ...content }),
      `${name}: your decision was recorded.`);
  }

  function namePerson(document: EvidenceDocument, name: string, personId: string) {
    const content = { documentId: document.id, documentState: document.state, name, personId: personId || null };
    save('/evidence/people', content, () => content, `${name} is linked to this case.`);
  }

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / <Link to={documentsPath}>Documents</Link> / Evidence</p>
    <PageHeading eyebrow={data.caseId} title={`Evidence of ${data.childName}`}
      description="Decide whether a filed document proves what the case needs. The coordinator closes the task afterwards." />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its evidence cannot be changed.</p>}

    {data.isOpen && groups.map(group => {
      const items = data.items.filter(item => group.areas.includes(item.area));
      return <Panel title={group.title} key={group.title}>
        {group.areas.includes('staffing') && !data.reviewsTiming && <p className="muted">Dates of service starts are not shown, because they
          may reveal consent. An administrator can give you the "Consent evidence" assignment on Case assignments.</p>}
        {items.length === 0 && <EmptyState message={group.empty} />}
        {items.map(item => {
          const key = evidenceKey(item), title = evidenceTitle(item);
          return <article className="commitment-row" key={key} data-evidence={key}>
            <h3>{title}</h3>
            <p><strong>{evidenceStatus[item.status]}</strong>{item.occurredAt && ` · ${time(item.occurredAt)}`}
              {item.area === 'intake' && item.about && ` · ${item.about}`}</p>
            {open?.key === key
              ? <>
                  <EvidenceFactsList item={item} target={open.target} />
                  <EvidenceForm key={open.target.targetHash} item={item} target={open.target} documents={data.documents}
                    signingSystems={data.signingSystems} documentsPath={documentsPath} busy={busy} onOpen={openOriginal}
                    onSubmit={(document, entries) => decide(item, open.target, document, entries)}
                    onCancel={() => { clear(); setOpen(null); }} />
                </>
              : <div className="action-row"><button className="secondary-button" disabled={busy}
                  aria-label={`Review: ${title}`} onClick={() => review(item)}>Review</button></div>}
            {item.reviews.length > 0 && <details>
              <summary>History</summary>
              <ul>{item.reviews.map(entry => <li key={entry.id}>{entry.decision === 'verified' ? 'Verified' : 'Rejected'} by {entry.by}, {time(entry.at)}
                , from {entry.document ?? 'an original reviewed offline'}: {entry.finding}</li>)}</ul>
            </details>}
          </article>;
        })}
      </Panel>;
    })}
    {data.isOpen && <DecisionMakers data={data} documentsPath={documentsPath} busy={busy} open={authority} onReview={reviewAuthority}
      onCancel={() => { clear(); setAuthority(null); }} onOpen={openOriginal} onDecide={decideAuthority} onName={namePerson} />}
  </>;
}
