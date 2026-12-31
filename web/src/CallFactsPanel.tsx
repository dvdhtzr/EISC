import type { ReactNode } from 'react';
import type { CallFacts, ConsentFact, Proof } from './callFacts';
import { consentPurpose, describeScope } from './consent';
import { requestStatus } from './documents';
import { disciplines } from './plan';
import { formatDeadline } from './queue';
import { Panel } from './WorkspaceComponents';

interface Row { key: string; name: string; fact: ReactNode; proof: Proof | null; hidden?: boolean }

const proofText = {
  verified: 'Verified by', reported: 'Not verified. Reported by', review: 'Check again before you rely on it. Last entry by'
};
const answers = { given: 'Allowed', refused: 'Refused', withdrawn: 'Withdrawn' };

function planText({ plan, today }: CallFacts) {
  if (!plan) return 'No plan on record.';
  if (plan.waiting) return `Signed on ${plan.signedOn}. Waiting for a supervisor.`;
  if (plan.effectiveTo && plan.effectiveTo < today) return `Signed on ${plan.signedOn}. It ended on ${plan.effectiveTo}.`;
  return `Signed on ${plan.signedOn}. ${plan.effectiveFrom > today ? 'It starts' : 'In effect from'} ${plan.effectiveFrom}${
    plan.effectiveTo ? ` to ${plan.effectiveTo}` : ''}.`;
}

const consentText = ({ answer, answeredOn, purpose, recipients, fields, channel }: ConsentFact) =>
  `${answers[answer]} on ${answeredOn}: ${consentPurpose(purpose).toLowerCase()}.${
    answer !== 'given' ? ' This counts now.' : recipients && fields && channel ? ` ${describeScope({ recipients, fields, channel })}` : ''}`;

function rows(facts: CallFacts): Row[] {
  const { access, starts, concern, requests, consents, promise, today } = facts;
  const missing = (key: string, name: string, scope: string): Row =>
    ({ key, name, fact: `You need the access ${scope} to see this. An administrator can grant it.`, proof: null, hidden: true });
  const unanswered = starts.filter(({ serviceId }) => !consents.some(item => item.serviceId === serviceId));
  return [
    access.plans ? { key: 'plan', name: 'Plan', fact: planText(facts), proof: facts.plan?.proof ?? null } : missing('plan', 'Plan', 'Family plan'),
    ...access.staffing ? starts.map(({ serviceId, discipline, startedOn, proof }) => ({
      key: `start-${serviceId}`, name: `Start of ${disciplines[discipline].toLowerCase()}`, proof,
      fact: !startedOn ? 'No start on record.' : proof?.status === 'verified' ? `Started on ${startedOn}.` : `Start reported on ${startedOn}.`
    })) : [missing('start', 'Start of services', 'Staffing')],
    ...access.staffing ? [{
      key: 'concern', name: 'Last concern', proof: concern?.proof ?? null,
      fact: concern ? <>{concern.text}<small>Raised on {concern.openedOn}. {concern.isOpen ? 'Still open.' : 'Solved, as the family said.'}
        {concern.otherOpen > 0 && ` ${concern.otherOpen} more open.`}</small></> : 'No concern on record.'
    }] : [],
    ...requests.length ? requests.map(({ id, label, recipient, requestedOn, state, proof }) => ({
      key: `request-${id}`, name: 'Open request', proof,
      fact: <>{label}, from {recipient}<small>Requested on {requestedOn}. {requestStatus[state]}.</small></>
    })) : [{ key: 'request', name: 'Open requests', fact: 'No open document requests.', proof: null }],
    ...access.consents ? [
      ...consents.map((item, index) => ({
        key: `consent-${index}`, name: `Consent, ${disciplines[item.discipline].toLowerCase()}`, fact: consentText(item), proof: item.proof
      })),
      ...unanswered.map(({ serviceId, discipline }) => ({
        key: `consent-${serviceId}`, name: `Consent, ${disciplines[discipline].toLowerCase()}`, fact: 'No consent on record.', proof: null
      })),
      ...consents.length || unanswered.length ? [] : [{ key: 'consent', name: 'Consent', fact: 'No consent on record.', proof: null }]
    ] : [missing('consent', 'Consent', 'Consent')],
    {
      key: 'promise', name: 'Last promise', proof: promise?.proof ?? null,
      fact: promise ? <>{promise.text}<small>Promised on {promise.promisedOn}, due on {promise.dueOn}. {
        !promise.isOpen ? 'Done.' : promise.dueOn < today ? 'Late.' : 'Open.'}</small></> : 'No promise on record.'
    }
  ];
}

export function CallFactsPanel({ facts, timeZone }: { facts: CallFacts; timeZone: string }) {
  return <Panel title="Before you call">
    <p className="muted">Tell the family only what is verified. Ask about everything else.</p>
    <div className="queue-table-wrap"><table className="queue-table data-table" aria-label="Facts before a call">
      <thead><tr><th scope="col">About</th><th scope="col">What EISC knows</th><th scope="col">Verified</th></tr></thead>
      <tbody>{rows(facts).map(({ key, name, fact, proof, hidden }) => <tr key={key} data-fact={key} data-proof={proof?.status ?? 'none'}>
        <td data-label="About"><strong>{name}</strong></td>
        <td data-label="What EISC knows">{fact}</td>
        <td data-label="Verified">{proof
          ? <span className={proof.status === 'review' ? 'attention-item' : undefined}>
              {proofText[proof.status]} {proof.by}, {formatDeadline(proof.at, timeZone)}</span>
          : <span className="muted">{hidden ? 'Not shown' : 'Nothing recorded'}</span>}</td>
      </tr>)}</tbody>
    </table></div>
  </Panel>;
}
