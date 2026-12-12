import { useParams } from 'react-router-dom';

export default function BillingLine() {
  const { lineId } = useParams();
  return (
    <section>
      <h1>Billing review — Line {lineId}</h1>
      <p>Milestone M0 stub. Implements brief p. 27 in M5.</p>
    </section>
  );
}
