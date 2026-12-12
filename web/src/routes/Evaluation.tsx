import { useParams } from 'react-router-dom';

export default function Evaluation() {
  const { caseId } = useParams();
  return (
    <section>
      <h1>MDE packet — {caseId}</h1>
      <p>Milestone M0 stub. Implements brief p. 26 in M5.</p>
    </section>
  );
}
