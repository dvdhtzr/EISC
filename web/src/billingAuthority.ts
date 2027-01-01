export type AuthorityKind = 'entity' | 'agreement' | 'enrollment' | 'rendering' | 'provider' | 'end';
export type PayerRoute = 'medicaid' | 'municipal_escrow';
export type AuthorityBasis = 'invented' | 'agency_approved';

export interface AuthorityRecord {
  id: string; kind: AuthorityKind; name: string | null; providerNumber: string | null; discipline: string | null; route: PayerRoute | null;
  accountId: string | null; endsId: string | null; startsOn: string | null; endsOn: string | null;
  endedOn: string | null; reference: string; basis: AuthorityBasis; note: string | null;
  enteredBy: string; createdAt: string;
}

export interface BillingAuthorityPage {
  today: string;
  records: AuthorityRecord[];
  people: { accountId: string; name: string }[];
}

// What a billing day has: the entity, route and people, and what is missing.
export interface LineAuthority {
  day: string;
  route: PayerRoute | null;
  entity: { id: string; name: string; providerNumber: string; basis: AuthorityBasis } | null;
  agreement: { id: string; reference: string; basis: AuthorityBasis } | null;
  enrollment: { id: string; reference: string; basis: AuthorityBasis } | null;
  people: { accountId: string; name: string; enrolled: boolean }[];
  holds: string[];
  submitted: { lineId: string; revision: number; at: string; authority: Omit<LineAuthority, 'submitted'> }[] | null;
}

export const authorityKinds: Record<Exclude<AuthorityKind, 'end'>, string> = {
  entity: 'Billing entity',
  agreement: 'Provider agreement',
  enrollment: 'Enrollment for a payer route',
  rendering: 'Coordinator enrollment',
  provider: 'Therapy provider'
};

export const routeLabels: Record<PayerRoute, string> = {
  medicaid: 'Medicaid, through the fiscal agent',
  municipal_escrow: 'Municipal escrow, through the fiscal agent'
};

export const basisLabels: Record<AuthorityBasis, string> = {
  invented: 'Invented for testing',
  agency_approved: 'Approved by the agency'
};

// Each hold says what is missing and who must act.
export const authorityHolds: Record<string, string> = {
  billing_entity_required: 'No billing entity covers this day. An administrator must record it under Who can bill.',
  billing_agreement_required: 'No provider agreement covers this day. An administrator must record it under Who can bill.',
  billing_enrollment_required: 'The agency has no enrollment for this payer route on this day. An administrator must record it under Who can bill.',
  payer_route_unknown: "The child's insurance on this day is not recorded, so the payer route is unknown. The coordinator must record it on the family page.",
  rendering_enrollment_required: 'A coordinator who did the work is not enrolled on this day. An administrator must record their enrollment under Who can bill.'
};

export function period(record: AuthorityRecord): string {
  const end = record.endedOn ?? record.endsOn;
  return end ? `${record.startsOn} to ${end}` : `From ${record.startsOn}`;
}
