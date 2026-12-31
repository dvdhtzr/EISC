import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { AssignmentCheckPanel } from '../AssignmentCheck';
import { useCaseSaves } from '../caseSaves';
import { originalName, requestStatus } from '../documents';
import { correctionStatus } from '../family';
import type { FamilyRecord, NameCorrection } from '../family';
import { NameDecisionForm, NameForm } from '../FamilyForms';
import { FamilyRecordForm } from '../FamilyRecordForm';
import type { FamilyEdit } from '../FamilyRecordForm';
import { FamilyRecordPanels } from '../FamilyRecordPanels';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const time = (value: string) => new Date(value).toLocaleString();

export default function Family() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => role === 'coordinator' || role === 'supervisor')
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<FamilyRecord | null>(null);
  const [correcting, setCorrecting] = useState(false);
  const [editing, setEditing] = useState<FamilyEdit | null>(null);
  const { busy, error, notice, setError, clear, run, save } = useCaseSaves<FamilyRecord>(root, session, onSessionExpired, saved => {
    setData(saved);
    setCorrecting(false);
    setEditing(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<FamilyRecord>(`${root}/family`));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You do not have access to the family record of this case.'
        : 'The family record could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  const openOriginal = ({ document }: NameCorrection) => void run(async () => {
    await downloadFile(`${root}/documents/${document.id}/original`, originalName(document));
    setData(await browserRequest<FamilyRecord>(`${root}/family`));
  }, `The original was downloaded as ${originalName(document)}. Open it from your downloads.`, 'The original could not be opened. Try again.');

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const pending = data.corrections.some(item => item.status === 'pending');

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {session.roles.includes('coordinator') && <> / <Link to={`${pages}/coordinator`}>Case workspace</Link></>}
      {' '}/ Child and family</p>
    <PageHeading eyebrow={data.caseId} title={data.childName ?? 'Child and family'}
      description={`Born ${data.birthDate ?? 'unknown'}. EI number ${data.eiNumber ?? 'unknown'}.`}
      actions={<div className="action-row">
        {data.canPropose && !pending &&
          <button className="primary-button" disabled={busy} onClick={() => { clear(); setEditing(null); setCorrecting(true); }}>Correct the name</button>}
        <Link className="secondary-button" to={`${pages}/documents`}>Documents</Link>
      </div>} />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its family record can be read and not changed.</p>}

    {correcting && <NameForm record={data} busy={busy} onCancel={() => setCorrecting(false)}
      onSubmit={fields => save('/family/names', fields, id => ({ id, ...fields }),
        'The correction was sent. The name changes when a supervisor approves it.')} />}

    {editing && <FamilyRecordForm key={`${editing.kind}:${editing.change}:${editing.entry?.id ?? 'new'}`} edit={editing} today={data.today}
      busy={busy} onCancel={() => setEditing(null)}
      onSubmit={fields => save('/family/records', { ...fields }, id => ({ id, ...fields }), 'Saved. Earlier entries stay in the history.')} />}

    <AssignmentCheckPanel key={data.assignment.state} record={data} check={data.assignment} busy={busy}
      onSubmit={fields => save('/family/assignment-checks', fields, id => ({ id, ...fields }),
        fields.outcome === 'confirmed' ? 'The assignment is checked.' : 'The problem was recorded. Your supervisor sees it in their queue.')} />

    <FamilyRecordPanels record={data} busy={busy} onEdit={edit => {
      clear();
      setCorrecting(false);
      setEditing(edit);
      window.scrollTo({ top: 0 });
    }} />

    <Panel title="Name corrections">
      {data.corrections.length === 0 && <EmptyState message="The name was never corrected." />}
      {data.corrections.map(item => <article className="commitment-row" key={item.id} data-correction={item.id}>
        <h3>{item.oldName ?? 'No name'} to {item.newName}</h3>
        <p><strong>{correctionStatus[item.status]}</strong> · {item.document.label}</p>
        <p>Proposed by {item.proposedBy}, {time(item.proposedAt)}: {item.reason}</p>
        {item.review && <p>{correctionStatus[item.status]} by {item.review.by}, {time(item.review.at)}: {item.review.finding}</p>}
        {item.form && <p>Change form for the city: <strong>{requestStatus[item.form.status]}</strong>.
          {!['verified', 'withdrawn'].includes(item.form.status) && ' Send it and record its return under Documents.'}</p>}
        <div className="action-row"><button className="secondary-button" disabled={busy}
          aria-label={`Open original of ${item.document.label} for ${item.newName}`} onClick={() => openOriginal(item)}>Open original</button></div>
        {item.canReview && <NameDecisionForm item={item} busy={busy}
          onSubmit={fields => save(`/family/names/${item.id}/reviews`, fields, id => ({ id, ...fields }),
            fields.decision === 'approved' ? `The name is now ${item.newName}. The change form for the city is open.`
              : 'The correction was rejected. The name stays as it was.')} />}
      </article>)}
    </Panel>
  </>;
}
