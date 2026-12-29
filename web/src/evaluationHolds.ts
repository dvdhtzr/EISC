import { humanize } from './queue';

// What still has to happen before the evaluation packet can be reviewed.
const labels: Record<string, string> = {
  pathway_review: 'Evaluation pathway review',
  packet_deadline_policy: 'Packet deadline policy',
  team_review: 'Team and discipline review',
  access_review: 'Language and access review',
  consent_access: 'Consent access assignment',
  domain_review: 'Five-domain evidence review',
  packet_documents: 'Packet documents',
  conditional_documents: 'Conditional documents',
  family_choice: 'Family assessment choice',
  health_followup: 'Open health-evidence follow-up'
};

export function packetHoldLabel(code: string): string {
  return labels[code] ?? humanize(code);
}
