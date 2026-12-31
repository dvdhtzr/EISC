import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import PolicyValueForm from '../PolicyValueForm';
import type { ProposalFields } from '../PolicyValueForm';
import { rejectionReason } from '../rejections';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';
import { activities, activityTitle, basisLabels, describe } from '../policyValues';
import type { Activity, Decision, PolicyValues as Values, Proposal, Rule } from '../policyValues';

type Context = { session: Session; onSessionExpired: () => void };

const root = '/api/workspace/policy-values';
const newId = () => crypto.randomUUID().replaceAll('-', '');
const time = (value: string) => new Date(value).toLocaleString();
const period = (item: { effectiveFrom: string; effectiveTo: string | null }) =>
  item.effectiveTo ? `${item.effectiveFrom} to ${item.effectiveTo}` : `From ${item.effectiveFrom}`;
const statusLabels = { in_effect: 'In effect', upcoming: 'Starts later', earlier: 'Not in effect' };

export default function PolicyValues() {
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => role === 'admin' || role === 'supervisor')
    ? <PolicyWorkspace {...context} />
    : <ErrorState message="Administrator or supervisor access required." />;
}

function PolicyWorkspace({ session, onSessionExpired }: Context) {
  const [values, setValues] = useState<Values | null>(null);
  const [open, setOpen] = useState<{ activity: Activity; rule: Rule | null } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  // Kept until the server answers, so that a retry repeats the same proposal.
  const retained = useRef<{ content: string; id: string; ruleId: string } | null>(null);

  const load = useCallback(async () => {
    try {
      setValues(await browserRequest<Values>(root));
      setError('');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError('Policy values could not be loaded.');
    }
  }, [onSessionExpired]);

  useEffect(() => { void load(); }, [load]);

  async function save(path: string, body: unknown, done: string) {
    if (busy) return;
    setBusy(true);
    setError('');
    setNotice('');

    try {
      setValues(await browserRequest<Values>(path, { method: 'POST', csrf: session.csrfToken, body }));
      setNotice(done);
      setOpen(null);
      retained.current = null;
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code) || (
        status === 403 ? 'Not allowed. A supervisor who is another person must decide.'
          : status === 400 ? 'The value was not accepted. Check that dates and minutes are in order and do not overlap.'
          : 'The outcome is uncertain. Choose the same action again. It is saved only once.'));
    } finally {
      setBusy(false);
    }
  }

  function propose(fields: ProposalFields) {
    const content = JSON.stringify([open?.rule?.id, fields]);
    if (retained.current?.content !== content) {
      const id = newId();
      retained.current = { content, id,
        ruleId: open?.rule?.id ?? `${fields.activity.replaceAll('_', '-')}-${id.slice(0, 8)}` };
    }
    void save(`${root}/proposals`, { id: retained.current.id, ruleId: retained.current.ruleId, ...fields },
      `${activityTitle(fields.activity)} was sent for approval. It has no effect yet.`);
  }

  function edit(activity: Activity, rule: Rule | null) {
    setError('');
    setNotice('');
    setOpen({ activity, rule });
  }

  if (!values) return error
    ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  // One row for each rule: the version in effect, else the next, else the last.
  const rank = { in_effect: 0, upcoming: 1, earlier: 2 };
  const leading = (activity: Activity) => {
    const rules = values.rules.filter(rule => rule.activity === activity);
    return [...new Set(rules.map(rule => rule.id))].map(id => rules.filter(rule => rule.id === id)
      .sort((a, b) => rank[a.status] - rank[b.status] || b.version - a.version)[0]);
  };
  // A new version always continues the newest one.
  const newest = (id: string) => values.rules.filter(rule => rule.id === id)
    .reduce((a, b) => a.version > b.version ? a : b);
  const others = values.rules.filter(rule => !leading(rule.activity).includes(rule));
  const closed = values.decisions.filter(item => item.decision !== 'approved');

  return <>
    <PageHeading eyebrow="AGENCY RULES" title="Policy values"
      description="The deadlines, dates, billing rules, rates and signing systems that EISC works with." />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}

    <Panel title="Waiting for approval">
      {values.proposals.length === 0 ? <EmptyState message="No proposals are waiting." />
        : values.proposals.map(proposal => <ProposalDecision key={proposal.id} proposal={proposal} busy={busy}
          current={values.rules.find(rule => rule.id === proposal.ruleId && rule.version === proposal.baseVersion) ?? null}
          onDecide={(decision, reason) => void save(`${root}/proposals/${proposal.id}/decision`, { decision, reason },
            `${activityTitle(proposal.activity)} was ${decision}.`)} />)}
    </Panel>

    {open && <PolicyValueForm key={`${open.activity}/${open.rule?.id}`} activity={open.activity} current={open.rule}
      today={values.today} busy={busy} onSubmit={propose} onCancel={() => setOpen(null)} />}

    <Panel title={`Values on ${values.today}`}>
      <div className="queue-table-wrap">
        <table className="queue-table data-table">
          <thead><tr><th>For</th><th>Value</th><th>Applies</th><th>Source</th><th>Actions</th></tr></thead>
          <tbody>{activities.flatMap(({ activity, title }) => {
            const rules = leading(activity);
            return [
              ...rules.map(rule => <tr key={rule.id} data-policy={activity}>
                <td><strong>{title}</strong><small>{rule.jurisdiction}</small></td>
                <Terms rule={rule} />
                <td><button type="button" className="link-button" disabled={busy}
                  aria-label={`Propose a change to ${title}, ${rule.id}`}
                  onClick={() => edit(activity, newest(rule.id))}>Propose a change</button></td>
              </tr>),
              ...(rules.length === 0 || activity === 'papone_external_signing' ? [<tr key={activity} data-policy={activity}>
                <td><strong>{title}</strong></td>
                <td colSpan={3} className="muted">{rules.length === 0
                  ? 'No value. EISC leaves this open until one is approved.' : 'Another system'}</td>
                <td><button type="button" className="link-button" disabled={busy} aria-label={`Propose a value for ${title}`}
                  onClick={() => edit(activity, null)}>Propose a value</button></td>
              </tr>] : [])
            ];
          })}</tbody>
        </table>
      </div>
    </Panel>

    <Panel title="Other versions">
      {others.length === 0 ? <EmptyState message="There are no other versions." />
        : <div className="queue-table-wrap"><table className="queue-table data-table">
          <thead><tr><th>For</th><th>Value</th><th>Applies</th><th>Source</th></tr></thead>
          <tbody>{others.map(rule => <tr key={`${rule.id}/${rule.version}`}>
            <td><strong>{activityTitle(rule.activity)}</strong><small>{rule.jurisdiction}</small></td>
            <Terms rule={rule} />
          </tr>)}</tbody>
        </table></div>}
    </Panel>

    {closed.length > 0 && <Panel title="Declined and withdrawn proposals">
      <div className="queue-table-wrap"><table className="queue-table data-table">
        <thead><tr><th>For</th><th>Value</th><th>Decision</th></tr></thead>
        <tbody>{closed.map((item: Decision) => <tr key={item.id}>
          <td><strong>{activityTitle(item.activity)}</strong><small>Proposed by {item.proposedBy}</small></td>
          <td><Lines activity={item.activity} value={item.value} /></td>
          <td>{item.decision === 'declined' ? 'Declined' : 'Withdrawn'} by {item.decidedBy}, {time(item.decidedAt)}
            <small>{item.reason}</small></td>
        </tr>)}</tbody>
      </table></div>
    </Panel>}
  </>;
}

function Lines({ activity, value }: { activity: Activity; value: Record<string, unknown> }) {
  return <>{describe(activity, value).map(line => <p key={line}>{line}</p>)}</>;
}

function Terms({ rule }: { rule: Rule }) {
  return <>
    <td><Lines activity={rule.activity} value={rule.value} /></td>
    <td>{statusLabels[rule.status]}<small>{period(rule)}, version {rule.version}</small></td>
    <td>{rule.source}, {rule.section}
      <small>{rule.basis ? `${basisLabels[rule.basis]}. Proposed by ${rule.proposedBy}, approved by ${rule.createdBy}, `
        : `Loaded outside this page by ${rule.createdBy}, `}{time(rule.createdAt)}</small></td>
  </>;
}

function ProposalDecision({ proposal, current, busy, onDecide }: {
  proposal: Proposal;
  current: Rule | null;
  busy: boolean;
  onDecide: (decision: Decision['decision'], reason: string) => void;
}) {
  const [reason, setReason] = useState('');
  const field = `policy-reason-${proposal.id}`;

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const button = (event.nativeEvent as SubmitEvent).submitter as HTMLButtonElement;
    onDecide(button.value as Decision['decision'], reason.trim());
  }

  return <article data-proposal={proposal.id}>
    <h3>{activityTitle(proposal.activity)}</h3>
    <Lines activity={proposal.activity} value={proposal.value} />
    {current && <p>It replaces version {current.version}: {describe(current.activity, current.value).join(' ')}</p>}
    <div className="fact-line">
      <p>{period(proposal)}</p>
      <p>{proposal.source}, {proposal.section}</p>
      <p>{basisLabels[proposal.basis]}</p>
      <p>Proposed by {proposal.proposedBy}, {time(proposal.proposedAt)}</p>
    </div>
    {proposal.canDecide || proposal.canWithdraw ? <form className="operational-form" onSubmit={submit}>
      <label htmlFor={field}>{proposal.canDecide ? 'What you checked, or why you decline' : 'Why you withdraw it'}</label>
      <input id={field} required minLength={10} maxLength={500} autoComplete="off" value={reason} disabled={busy}
        onChange={event => setReason(event.target.value)} />
      <div className="action-row">
        {proposal.canDecide ? <>
          <button type="submit" className="primary-button" value="approved" disabled={busy}>Approve value</button>
          <button type="submit" className="secondary-button" value="declined" disabled={busy}>Decline</button>
        </> : <button type="submit" className="secondary-button" value="withdrawn" disabled={busy}>Withdraw proposal</button>}
      </div>
    </form> : null}
    {!proposal.canDecide && <p className="muted">A supervisor who is another person must approve this.</p>}
  </article>;
}
