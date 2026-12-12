import { useParams } from 'react-router-dom';

export default function DraftingReview() {
  const { caseId, draftId } = useParams();
  return (
    <section>
      <h1>Draft review — {caseId} / {draftId}</h1>
      <p>Milestone M0 stub. Implements brief p. 28 in M6 (AI OFF by default).</p>
    </section>
  );
}
