import { useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest, roleLabel } from '../auth';
import type { Session } from '../auth';
import { ErrorState, PageHeading, Panel } from '../WorkspaceComponents';

type Scope = 'plans' | 'transition' | 'staffing' | 'documents_review' | 'consents' | 'coordination_assignment'
  | 'evaluation' | 'billing' | 'billing_review' | 'audit_export';

interface Access {
  caseId: string;
  status: string;
  coordinatorId: string;
  assignments: { id: string; accountId: string; scope: Scope;
    startedAt: string; endsAt: string | null; approverId: string }[];
  reviewers: string[];
  billers: string[];
  evaluators: string[];
}

const scopes: { scope: Scope; title: string; purpose: string }[] = [
  { scope: 'plans', title: 'Family plan',
    purpose: 'Lets the case\'s coordinator read the plan and enter the one that the family signed.' },
  { scope: 'transition', title: 'Transition and closing',
    purpose: 'Lets the case\'s coordinator record the transition plan and district notification, and close the case.' },
  { scope: 'staffing', title: 'Staffing',
    purpose: 'Lets the case\'s coordinator work on staffing and close first-visit tasks.' },
  { scope: 'documents_review', title: 'Evidence review',
    purpose: 'Lets a supervisor verify documents for this case. Evidence they verified counts only while they keep this assignment.' },
  { scope: 'consents', title: 'Consent',
    purpose: 'Lets the case\'s coordinator read and enter what the family signed, refused or withdrew. Lets a supervisor who reviews evidence approve a consent, and verify the dates of a service start. In the evaluation packet, the evaluator and the supervisor need it for the consent documents.' },
  { scope: 'coordination_assignment', title: 'Coverage and reassignment',
    purpose: 'Lets a supervisor see this case in the supervision queue, start or end temporary coverage, and reassign the case.' },
  { scope: 'evaluation', title: 'Evaluation',
    purpose: 'Lets an evaluator see this case in the evaluation queue and work on its evaluation. An evaluation team review counts only while its members keep this assignment.' },
  { scope: 'billing', title: 'Billing',
    purpose: 'Lets a biller calculate the case\'s days, and record submissions, payments and corrections.' },
  { scope: 'billing_review', title: 'Billing review',
    purpose: 'Lets a supervisor confirm billable activity and approve the case\'s claims, payments and differences.' },
  { scope: 'audit_export', title: 'Reviewer export',
    purpose: 'Lets a supervisor prepare, open and download the complete export of this case for a reviewer. It can also be granted on a closed case.' }
];

export default function CaseAccess() {
  const { session, onSessionExpired } = useOutletContext<{
    session: Session; onSessionExpired: () => void;
  }>();

  return session.roles.includes('admin')
    ? <AccessWorkspace session={session} onSessionExpired={onSessionExpired} />
    : <ErrorState message="Administrator access required." />;
}

function AccessWorkspace({ session, onSessionExpired }: {
  session: Session; onSessionExpired: () => void;
}) {
  const [caseId, setCaseId] = useState('');
  const [access, setAccess] = useState<Access | null>(null);
  const [selected, setSelected] = useState<Partial<Record<Scope, string>>>({});
  const [ending, setEnding] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  // Kept until the server answers, so that a retry repeats the same grant.
  const retained = useRef<{ target: string; id: string } | null>(null);

  const root = (id: string) => `/api/admin/cases/${encodeURIComponent(id)}/assignments`;

  async function run(path: string, body?: unknown, done = '') {
    if (busy) return;
    setBusy(true);
    setError('');
    setNotice('');

    try {
      setAccess(await browserRequest<Access>(path, body
        ? { method: 'POST', csrf: session.csrfToken, body } : {}));
      setNotice(done);
      setEnding('');
      setSelected({});
      retained.current = null;
    } catch (failure) {
      if (!body) setAccess(null);
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409].includes(status)) retained.current = null;
      setError(status === 403
        ? body
          ? 'Not allowed. You cannot grant access to yourself, or on a case that you coordinate.'
          : 'This case is not available. Check the case ID.'
        : status === 409
          ? 'Not granted. The case must be open (except for a reviewer export), and the account must be active, eligible and not already assigned. Open the case again to check.'
          : status === 400 ? 'The request was rejected.'
          : 'The outcome is uncertain. Try the same action again.');
    } finally {
      setBusy(false);
    }
  }

  function open(event: FormEvent) {
    event.preventDefault();
    if (caseId.trim()) void run(root(caseId.trim()));
  }

  function grant(scope: Scope, accountId: string) {
    if (!access || !accountId) return;
    const target = `${access.caseId}/${scope}/${accountId}`;
    if (retained.current?.target !== target)
      retained.current = { target, id: crypto.randomUUID().replaceAll('-', '') };
    void run(root(access.caseId), { id: retained.current.id, scope, accountId },
      `Access granted to ${accountId}.`);
  }

  return <>
    <PageHeading eyebrow="ADMINISTRATION" title="Case assignments"
      description="Grant or end the case access that staffing, closing, evaluation, review, supervision and billing need." />

    <Panel title="Find a case">
      <form className="operational-form" onSubmit={open}>
        <label htmlFor="access-case">Exact case ID</label>
        <input id="access-case" required maxLength={200} value={caseId}
          onChange={event => setCaseId(event.target.value)} />
        <div className="action-row">
          <button type="submit" className="primary-button" disabled={busy}>Open case</button>
        </div>
      </form>
    </Panel>

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}

    {access && <Panel title={`Case ${access.caseId}`}>
      <p>Status: {access.status}. Coordinator: {access.coordinatorId}.</p>
      {scopes.map(({ scope, title, purpose }) => {
        const current = access.assignments.filter(item => item.scope === scope);
        const review = !['plans', 'transition', 'staffing'].includes(scope);
        const [role, eligible] = scope === 'billing' ? ['biller', access.billers] as const
          : scope === 'evaluation' ? ['evaluator', access.evaluators] as const
          : scope === 'consents' ? ['supervisor or evaluator', [...new Set([...access.reviewers, ...access.evaluators])]] as const
          : ['supervisor', access.reviewers] as const;
        const reviewer = selected[scope] ?? '';
        const reviewers = eligible.filter(id =>
          !current.some(item => item.accountId === id));
        const covered = current.some(item => item.accountId === access.coordinatorId);

        return <section className="commitment-row" key={scope} data-access-scope={scope}>
          <h3>{title}</h3>
          <p className="muted">{purpose}</p>
          {current.length === 0 && <p>Nobody has this access.</p>}
          {current.map(item => <div key={item.id}>
            <p><strong>{item.accountId}</strong> since {new Date(item.startedAt).toLocaleString()},
              approved by {item.approverId}
              {item.endsAt && `, until ${new Date(item.endsAt).toLocaleString()}`}</p>
            {ending === item.id
              ? <div className="action-row">
                  <button className="primary-button" disabled={busy}
                    onClick={() => void run(`${root(access.caseId)}/${encodeURIComponent(item.id)}/end`,
                      {}, `Access ended for ${item.accountId}.`)}>Confirm: end access</button>
                  <button className="secondary-button" disabled={busy}
                    onClick={() => setEnding('')}>Keep access</button>
                </div>
              : <button className="secondary-button" disabled={busy}
                  onClick={() => setEnding(item.id)}>End access</button>}
          </div>)}
          {scope === 'consents' && access.status === 'open' && !covered && <div className="action-row">
            <button className="primary-button" disabled={busy}
              onClick={() => grant(scope, access.coordinatorId)}>Grant to {access.coordinatorId}</button>
          </div>}
          {(access.status === 'open' || scope === 'audit_export') && (review
            ? reviewers.length === 0
              ? <p className="muted">No other eligible {role} account is available.</p>
              : <div className="operational-form">
                  <label htmlFor={`access-reviewer-${scope}`}>{scope === 'consents' ? 'Supervisor or evaluator' : roleLabel(role)}</label>
                  <select id={`access-reviewer-${scope}`} value={reviewer} disabled={busy}
                    onChange={event => setSelected({ ...selected, [scope]: event.target.value })}>
                    <option value="">Select a {role}</option>
                    {reviewers.map(id => <option key={id}>{id}</option>)}
                  </select>
                  <div className="action-row">
                    <button className="primary-button" disabled={busy || !reviewer}
                      onClick={() => grant(scope, reviewer)}>Grant access</button>
                  </div>
                </div>
            : !covered && <div className="action-row">
                <button className="primary-button" disabled={busy}
                  onClick={() => grant(scope, access.coordinatorId)}>
                  Grant to {access.coordinatorId}</button>
              </div>)}
        </section>;
      })}
    </Panel>}
  </>;
}
