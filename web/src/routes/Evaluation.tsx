import { useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';

interface EvaluationData {
  caseId: string;
  knownAt: string;
  timeZone: string;
  referralDate: string;
  decision: { blocked: boolean; reason: string | null; followupOwnerId: string | null };
  consentAccess: boolean;
  consents: {
    id: string; version: number; serviceId: string; purpose: string;
    recipients: string[]; fields: string[]; channel: string;
    signedAt: string; revokedAt: string | null; evidenceBlobId: string;
  }[];
  verifiedEvidence: { sourceBlobId: string; kind: string }[];
  followups: {
    id: string; ownerId: string; kind: string; status: string;
    dueAt: string; deadlineBasis: string;
  }[];
}

type WorkspaceContext = { session: Session; onSessionExpired: () => void };

export default function Evaluation() {
  const { caseId } = useParams();
  const context = useOutletContext<WorkspaceContext>();
  if (!caseId) return <p role="alert">Case reference required.</p>;
  return <EvaluationPanel key={`${context.session.agencyId}:${context.session.actorId}:${caseId}`}
    caseId={caseId} context={context} />;
}

function EvaluationPanel({ caseId, context }: { caseId: string; context: WorkspaceContext }) {
  const [data, setData] = useState<EvaluationData | null>(null);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError('');
    browserRequest<EvaluationData>(
      `/api/workspace/cases/${encodeURIComponent(caseId)}/evaluation`,
      { signal: controller.signal }
    ).then(value => {
      if (!controller.signal.aborted) setData(value);
    }).catch(e => {
      if (controller.signal.aborted) return;
      if (e instanceof ApiError && e.status === 401) context.onSessionExpired();
      else setError(e instanceof ApiError && e.status === 403
        ? 'You do not have an active evaluation assignment for this case.'
        : 'The evaluation workspace is unavailable. Please retry.');
    });
    return () => controller.abort();
  }, [caseId, retry, context.onSessionExpired]);

  return <section className="evaluation-workspace">
    <Link to="/queue">Back to work queue</Link>
    <h1>Evaluation {data ? `- ${data.caseId}` : ''}</h1>
    <button className="secondary-button" onClick={() => setRetry(v => v + 1)}>Refresh</button>
    {error && <p className="error-message" role="alert">{error}</p>}
    {!data && !error && <p role="status">Loading evaluation...</p>}
    {data && <EvaluationDetails data={data} />}
  </section>;
}

function EvaluationDetails({ data }: { data: EvaluationData }) {
  const local = (value: string) => new Intl.DateTimeFormat(undefined, {
    dateStyle: 'medium', timeStyle: 'short', timeZone: data.timeZone
  }).format(new Date(value));

  return <div className="evaluation-grid">
    <section className="evaluation-panel">
      <h2>Health evidence readiness</h2>
      <strong>{data.decision.blocked ? 'Blocked' : 'Health evidence requirement satisfied'}</strong>
      {data.decision.blocked && <p>Missing independently verified signed health evidence.</p>}
      <p>Referral date: {data.referralDate}</p>
      <p>Current as of {local(data.knownAt)}</p>
      <h3>Next action</h3>
      <p>{data.decision.blocked
        ? `Coordinate evidence collection with ${data.decision.followupOwnerId ?? 'the assigned coordinator'}. Independent verification is required.`
        : 'Continue the authorized packet workflow. Other packet requirements still apply.'}</p>
    </section>
    <EvaluationEvidence data={data} local={local} />
  </div>;
}

function EvaluationEvidence({ data, local }: {
  data: EvaluationData; local: (value: string) => string;
}) {
  return <>
    <section className="evaluation-panel">
      <h2>Consent purpose and scope</h2>
      {!data.consentAccess
        ? <p>Consent details require a separate authorized assignment.</p>
        : data.consents.length === 0
          ? <p>No consent records are available.</p>
          : data.consents.map(c => <article className="evaluation-record" key={c.id}>
            <h3>{c.purpose}</h3>
            <p>Service: {c.serviceId}</p>
            <p>Recipients: {c.recipients.join(', ') || 'None recorded'}</p>
            <p>Permitted fields: {c.fields.join(', ') || 'None recorded'}</p>
            <p>Channel: {c.channel}</p>
            <p>Signed: {local(c.signedAt)}</p>
            <p>{c.revokedAt ? `Revoked: ${local(c.revokedAt)}` : 'No revocation recorded'}</p>
            <p>Evidence: {c.evidenceBlobId} | Version {c.version}</p>
          </article>)}
    </section>
    <section className="evaluation-panel">
      <h2>Independently verified evidence</h2>
      <p>Reported facts alone do not establish signed clinical evidence.</p>
      {data.verifiedEvidence.length === 0
        ? <p>No qualifying verified health evidence is available.</p>
        : data.verifiedEvidence.map(e => <article className="evaluation-record"
            key={e.sourceBlobId}>
            <strong>Verified signed health evidence</strong>
            <p>Source reference: {e.sourceBlobId}</p>
          </article>)}
    </section>
    <section className="evaluation-panel">
      <h2>Existing follow-up commitments</h2>
      {data.followups.length === 0 && <p>No health-evidence follow-up recorded.</p>}
      {data.followups.map(task => <article className="evaluation-record" key={task.id}>
        <strong>Obtain signed health evidence</strong>
        <p>Assigned to: {task.ownerId}</p>
        <p>Due: {local(task.dueAt)}</p>
        <p>Status: {task.status}</p>
        <p>Deadline basis: {task.deadlineBasis}</p>
      </article>)}
      <p>Follow-up ownership and independent verification remain separate responsibilities.</p>
    </section>
  </>;
}
