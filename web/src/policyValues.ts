export type Activity = 'assignment_check' | 'initial_contact' | 'initial_appointment' | 'mde_packet' | 'referral_day_45'
  | 'nyc_service_start' | 'state_service_start' | 'transition' | 'service_coordination_billing'
  | 'service_coordination_rate' | 'evaluation_rate' | 'direct_service_rate' | 'rate_modifier' | 'claim_filing_limit'
  | 'record_retention' | 'exposure_reporting' | 'papone_external_signing';

export type Basis = 'invented' | 'agency_approved';

interface Terms {
  activity: Activity;
  jurisdiction: string;
  source: string;
  section: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  value: Record<string, unknown>;
}

export interface Rule extends Terms {
  id: string;
  version: number;
  status: 'in_effect' | 'upcoming' | 'earlier';
  createdBy: string;
  createdAt: string;
  // Values loaded outside this page have no proposal.
  basis: Basis | null;
  proposedBy: string | null;
  reason: string | null;
}

export interface Proposal extends Terms {
  id: string;
  ruleId: string;
  baseVersion: number;
  basis: Basis;
  proposedBy: string;
  proposedAt: string;
  canDecide: boolean;
  canWithdraw: boolean;
}

export interface Decision extends Proposal {
  decision: 'approved' | 'declined' | 'withdrawn';
  reason: string;
  version: number | null;
  decidedBy: string;
  decidedAt: string;
}

export interface PolicyValues {
  today: string;
  rules: Rule[];
  proposals: Proposal[];
  decisions: Decision[];
}

export interface BirthBand {
  birth_start: string; birth_end: string; eligibility_start: string; eligibility_end: string;
}
export interface UnitBand { minimumMinutes: string; maximumMinutes: string; units: string }
export interface VisitRate { discipline: string; mode: string; amount: string; caregiverLog: boolean }

// What the form holds. Each kind of value uses only its own fields.
export interface Draft {
  days: string;
  reliefDays: string;
  inclusive: boolean;
  lateReferral: string;
  lateEligibility: string;
  births: BirthBand[];
  kinds: string[];
  channels: string[];
  midnight: boolean;
  units: UnitBand[];
  amount: string;
  coreAmount: string;
  supplementalAmount: string;
  visits: VisitRate[];
  percent: string;
  zipCodes: string;
  modifierActivities: string[];
  modifierModes: string[];
  system: string;
  approved: boolean;
  caseYears: string;
  billingYears: string;
  custodian: string;
}

export const activities: { activity: Activity; title: string }[] = [
  { activity: 'assignment_check', title: 'Assignment check deadline' },
  { activity: 'initial_contact', title: 'Initial contact deadline' },
  { activity: 'initial_appointment', title: 'Initial appointment deadline' },
  { activity: 'mde_packet', title: 'Evaluation packet deadline' },
  { activity: 'referral_day_45', title: 'Day 45 after referral' },
  { activity: 'nyc_service_start', title: 'NYC service-start deadline' },
  { activity: 'state_service_start', title: 'State service-start deadline' },
  { activity: 'transition', title: 'Transition dates' },
  { activity: 'service_coordination_billing', title: 'Service coordination billing rules' },
  { activity: 'service_coordination_rate', title: 'Service coordination rate' },
  { activity: 'evaluation_rate', title: 'Evaluation rates' },
  { activity: 'direct_service_rate', title: 'Visit rates' },
  { activity: 'rate_modifier', title: 'Rate modifier by ZIP code' },
  { activity: 'claim_filing_limit', title: 'Claim filing limit' },
  { activity: 'record_retention', title: 'Record retention' },
  { activity: 'exposure_reporting', title: 'Exposure report deadline' },
  { activity: 'papone_external_signing', title: 'Approved signing system' }
];

export const activityTitle = (activity: string) =>
  activities.find(item => item.activity === activity)?.title ?? activity;

export const kindLabels: Record<string, string> = {
  service_coordination: 'Service coordination',
  staffing_call: 'Staffing call',
  contact_attempt: 'Contact attempt',
  voicemail: 'Voicemail',
  written_update: 'Written update',
  filing: 'Filing'
};

export const channelLabels: Record<string, string> = {
  live_phone: 'Phone call',
  in_person: 'In person'
};

export const disciplineLabels: Record<string, string> = {
  speech: 'Speech',
  special_instruction: 'Special instruction',
  physical_therapy: 'Physical therapy',
  occupational_therapy: 'Occupational therapy'
};

export const modeLabels: Record<string, string> = {
  home: 'At home',
  community: 'In the community',
  facility: 'At a facility',
  telehealth: 'Telehealth'
};

// The modifier is for delivery in person only. It never covers service coordination.
export const modifierModeLabels: Record<string, string> = {
  home: 'At home', community: 'In the community', facility: 'At a facility'
};

export const modifierActivityLabels: Record<string, string> = {
  core_evaluation: 'Core evaluation',
  supplemental_evaluation: 'Supplemental evaluation',
  ...disciplineLabels
};

export const basisLabels: Record<Basis, string> = {
  invented: 'Invented for testing',
  agency_approved: 'Agency-approved'
};

const emptyBirths = { birth_start: '', birth_end: '', eligibility_start: '', eligibility_end: '' };
export const newBirths = (): BirthBand => ({ ...emptyBirths });
export const newUnits = (): UnitBand => ({ minimumMinutes: '', maximumMinutes: '', units: '' });
export const newVisitRate = (): VisitRate => ({ discipline: '', mode: '', amount: '', caregiverLog: false });

// The value a new proposal starts from, when no version is approved yet.
export const startingValues: Partial<Record<Activity, Record<string, unknown>>> = {
  claim_filing_limit: { calendar_days: 90, relief_days: 30 },
  record_retention: { case_record_years: 6, billing_record_years: 6, custodian: '' },
  exposure_reporting: { reporting_days: 7 },
  rate_modifier: { percent: 4 }
};

export function toDraft(value: Record<string, unknown> = {}): Draft {
  const text = (name: string) => value[name] === undefined ? '' : String(value[name]);
  const money = (name: string) => value[name] === undefined ? '' : Number(value[name]).toFixed(2);
  return {
    days: text(value.reporting_days === undefined ? 'calendar_days' : 'reporting_days'),
    reliefDays: text('relief_days'),
    inclusive: value.anchor_is_day_one === true,
    lateReferral: text('late_referral_days_before_birthday'),
    lateEligibility: text('late_eligibility_days_before_birthday'),
    births: (value.cpse_eligibility_bands as BirthBand[] | undefined) ?? [newBirths()],
    kinds: (value.eligibleKinds as string[] | undefined) ?? [],
    channels: (value.eligibleChannels as string[] | undefined) ?? [],
    midnight: value.splitAtLocalMidnight !== false,
    units: (value.unitBands as Record<keyof UnitBand, number>[] | undefined)?.map(band => ({
      minimumMinutes: String(band.minimumMinutes), maximumMinutes: String(band.maximumMinutes),
      units: String(band.units)
    })) ?? [newUnits()],
    amount: money('amountPerUnit'),
    coreAmount: money('coreAmount'),
    supplementalAmount: money('supplementalAmount'),
    visits: (value.visits as Record<string, unknown>[] | undefined)?.map(rate => ({
      discipline: String(rate.discipline), mode: String(rate.mode), amount: Number(rate.amountPerVisit).toFixed(2),
      caregiverLog: rate.caregiverLogRequired === true
    })) ?? [newVisitRate()],
    percent: text('percent'),
    zipCodes: (value.zipCodes as string[] | undefined)?.join(', ') ?? '',
    modifierActivities: (value.activities as string[] | undefined) ?? [],
    modifierModes: (value.modes as string[] | undefined) ?? [],
    system: text('system'),
    approved: value.approved !== false,
    caseYears: text('case_record_years'),
    billingYears: text('billing_record_years'),
    custodian: text('custodian')
  };
}

export function toValue(activity: Activity, draft: Draft): Record<string, unknown> {
  switch (activity) {
    case 'transition':
      return {
        late_referral_days_before_birthday: Number(draft.lateReferral),
        ...(draft.lateEligibility && { late_eligibility_days_before_birthday: Number(draft.lateEligibility) }),
        cpse_eligibility_bands: draft.births
      };
    case 'service_coordination_billing':
      return {
        eligibleKinds: draft.kinds,
        excludedKinds: Object.keys(kindLabels).filter(kind => !draft.kinds.includes(kind)),
        eligibleChannels: draft.channels,
        unitBands: draft.units.map(band => ({
          minimumMinutes: Number(band.minimumMinutes), maximumMinutes: Number(band.maximumMinutes),
          units: Number(band.units)
        })),
        splitAtLocalMidnight: draft.midnight
      };
    case 'service_coordination_rate':
      return { currency: 'USD', amountPerUnit: Number(draft.amount) };
    case 'evaluation_rate':
      return { currency: 'USD', coreAmount: Number(draft.coreAmount), supplementalAmount: Number(draft.supplementalAmount) };
    case 'direct_service_rate':
      return {
        currency: 'USD', visits: draft.visits.map(rate => ({
          discipline: rate.discipline, mode: rate.mode, amountPerVisit: Number(rate.amount),
          caregiverLogRequired: rate.caregiverLog
        }))
      };
    case 'rate_modifier':
      return {
        percent: Number(draft.percent), zipCodes: zipList(draft.zipCodes),
        activities: draft.modifierActivities, modes: draft.modifierModes
      };
    case 'papone_external_signing':
      return { approved: draft.approved, system: draft.system.trim() };
    case 'referral_day_45':
      return { calendar_days: 45, anchor_is_day_one: true };
    case 'claim_filing_limit':
      return { calendar_days: Number(draft.days), relief_days: Number(draft.reliefDays) };
    case 'exposure_reporting':
      return { reporting_days: Number(draft.days) };
    case 'record_retention':
      return { case_record_years: Number(draft.caseYears), billing_record_years: Number(draft.billingYears), custodian: draft.custodian.trim() };
    default:
      return { calendar_days: Number(draft.days), anchor_is_day_one: draft.inclusive };
  }
}

// The value in words, one line for each part.
export function describe(activity: Activity, value: Record<string, unknown>): string[] {
  const draft = toDraft(value);
  switch (activity) {
    case 'transition':
      return [
        `Late referral: fewer than ${draft.lateReferral} days before the third birthday.`,
        ...(draft.lateEligibility ? [`Late eligibility: fewer than ${draft.lateEligibility} days before it.`] : []),
        ...draft.births.map(band => `Born ${band.birth_start} to ${band.birth_end}: `
          + `eligible ${band.eligibility_start} to ${band.eligibility_end}.`)
      ];
    case 'service_coordination_billing':
      return [
        `Counts: ${draft.kinds.map(kind => kindLabels[kind] ?? kind).join(', ')}.`,
        `By: ${draft.channels.map(channel => channelLabels[channel] ?? channel).join(', ')}.`,
        ...draft.units.map(band => `${band.minimumMinutes} to ${band.maximumMinutes} minutes: `
          + `${band.units} unit${band.units === '1' ? '' : 's'}.`),
        draft.midnight ? 'Time is split at midnight.' : 'Time is not split at midnight.'
      ];
    case 'service_coordination_rate':
      return [`$${draft.amount} for each unit.`];
    case 'evaluation_rate':
      return [`Core evaluation: $${draft.coreAmount}.`, `Supplemental evaluation: $${draft.supplementalAmount}.`];
    case 'direct_service_rate':
      return draft.visits.map(rate => `${disciplineLabels[rate.discipline] ?? rate.discipline}, `
        + `${(modeLabels[rate.mode] ?? rate.mode).toLowerCase()}: $${rate.amount} a visit`
        + `${rate.caregiverLog ? ', with a caregiver log' : ''}.`);
    case 'rate_modifier':
      return [
        `${draft.percent}% more for ZIP codes ${draft.zipCodes}.`,
        `For: ${draft.modifierActivities.map(a => modifierActivityLabels[a] ?? a).join(', ')}.`,
        `Delivered: ${draft.modifierModes.map(m => (modifierModeLabels[m] ?? m).toLowerCase()).join(', ')}.`
      ];
    case 'papone_external_signing':
      return [`${draft.system}: ${draft.approved ? 'approved' : 'not approved'}.`];
    case 'claim_filing_limit':
      return [`${draft.days} days after the service day.`, `After relief: ${draft.reliefDays} days after the written acknowledgment.`];
    case 'exposure_reporting':
      return [`Report an exposure within ${draft.days} days of its discovery.`];
    case 'record_retention':
      return [`Case records: ${draft.caseYears} years after the last service day.`,
        `Billing records: ${draft.billingYears} years after the last billed service day.`, `Kept by: ${draft.custodian}.`];
    default:
      return [`${draft.days} calendar days. The starting date ${draft.inclusive ? 'is day 1' : 'is not counted'}.`];
  }
}

// ZIP codes as typed, separated by commas or spaces.
export const zipList = (text: string) => text.split(/[\s,]+/).filter(zip => zip !== '');
