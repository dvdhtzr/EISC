import { Link } from 'react-router-dom';
import { Panel } from './WorkspaceComponents';

export interface AssignmentQueueData {
  // Nobody approved a deadline for today, so nothing can be late.
  policyMissing: boolean;
  waiting: number;
  cases: { caseId: string; referralDate: string; dueOn: string | null; late: boolean; coordinatorId: string | null;
    note: string | null; canOpen: boolean }[];
}

export function AssignmentQueue({ data }: { data: AssignmentQueueData }) {
  return <Panel title="Assignment checks">
    {data.policyMissing && <div className="notice">Nobody has approved a deadline for this check. New assignments are not
      followed up until somebody does. <Link to="/policy-values">Open policy values</Link></div>}
    <p>{data.cases.length} late or with a problem · {data.waiting} still in time</p>
    {data.cases.length > 0 && <div className="queue-table-wrap">
      <table className="queue-table data-table" aria-label="Assignment checks">
        <thead><tr><th scope="col">Case</th><th scope="col">Coordinator</th><th scope="col">Due</th><th scope="col">Status</th></tr></thead>
        <tbody>{data.cases.map(item => <tr key={item.caseId} data-assignment-case={item.caseId}>
          <td data-label="Case">{item.canOpen
            ? <Link to={`/cases/${encodeURIComponent(item.caseId)}/supervision`} aria-label={`Supervise ${item.caseId}`}>{item.caseId}</Link>
            : item.caseId}<small>Referral {item.referralDate}</small></td>
          <td data-label="Coordinator">{item.coordinatorId ?? 'Unassigned'}</td>
          <td data-label="Due">{item.dueOn ?? 'No deadline'}</td>
          <td data-label="Status">{item.late && <span className="task-status overdue">Late</span>}
            {item.note && <span className="attention-item">{item.note}</span>}</td>
        </tr>)}</tbody>
      </table>
    </div>}
    {data.cases.some(item => !item.canOpen) && <p className="muted">
      A case without a link has no access for you yet. You see it because you verified its referral. An administrator can assign a supervisor.</p>}
  </Panel>;
}
