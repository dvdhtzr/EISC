import { money } from './billing';
import type { LineDeposit, LineMoney as Money } from './deposits';
import { Panel } from './WorkspaceComponents';

// What the line was expected to bring and what came of it. EISC moves no money and records no payroll.
export default function LineMoney({ value, deposits }: { value: Money; deposits: LineDeposit[] }) {
  return <Panel title="Money">
    <dl>
      <dt>Expected</dt><dd>{money(value.expected)}</dd>
      <dt>Allowed by the payer</dt><dd>{value.allowed === null ? 'Not shown on the remittance advice' : money(value.allowed)}</dd>
      <dt>Paid</dt><dd>{money(value.paid)}{value.reversed > 0 && <> after {money(value.reversed)} taken back</>}</dd>
      <dt>Outstanding</dt><dd>{value.outstanding === null ? 'Not submitted' : money(value.outstanding)}</dd>
      <dt>Adjustment</dt><dd>{value.adjustment ?? 'None'}</dd>
    </dl>
    {deposits.length === 0 ? <p>No bank deposit holds a remittance of this line.</p>
      : <ul>{deposits.map(d => <li key={d.evidenceId}>
        {money(d.amount)} in deposit {d.bankReference} of {d.depositedOn},{' '}
        {d.status === 'matched' ? 'matched' : 'still unmatched'}.
      </li>)}</ul>}
  </Panel>;
}
