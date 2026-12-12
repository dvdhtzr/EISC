import { useParams } from 'react-router-dom';

export default function Coordinator() {
  const { caseId } = useParams();
  return (
    <section>
      <h1>A coordinator's next call — {caseId}</h1>
      <p>Milestone M0 stub. Implements brief p. 25 in M5.</p>
    </section>
  );
}
