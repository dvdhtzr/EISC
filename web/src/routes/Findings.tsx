import { useCallback, useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { AccessForm, ConclusionForm, FamilyChoiceForm, ItemsForm, TeamForm } from '../FindingForms';
import { arrangements, choices, disciplines, dispositions, domains, feasibilities, outcomes, sources, support } from '../findings';
import type { AccessRecord, Area, ChoiceRecord, ConclusionRecord, Findings as FindingsData, ItemRecord, ReportRecord, TeamRecord,
  Version } from '../findings';
import { packetLabels } from '../packet';
import type { PacketKind } from '../packet';
import { ErrorState, LoadingState, PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const time = (value: string) => new Date(value).toLocaleString();

export default function Findings() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => role === 'evaluator' || role === 'supervisor')
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Evaluator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/findings`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<FindingsData | null>(null);
  const { busy, error, notice, setError, save } = useCaseSaves<FindingsData>(root, session, onSessionExpired, setData);

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<FindingsData>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You do not have access to the evaluation of this case.' : 'The team and findings could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const record = (path: string, documentId: string, content: object, done: string) => {
    const body = { documentId, ...content };
    save(path, body, () => body, done);
  };
  const team = data.team.versions.at(0);
  const teamId = team?.record ? team.id : null;
  const common = { actorId: session.actorId, packetPath: `${pages}/packet` };

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {' '}/ {session.roles.includes('evaluator') && <><Link to={`${pages}/evaluation`}>Evaluation</Link> / </>}
      <Link to={`${pages}/packet`}>Evaluation packet</Link> / Team and findings</p>
    <PageHeading eyebrow={data.caseId} title={`Team and findings of ${data.childName}`}
      description="The supervisor who verified a document records what it shows. EISC decides nothing about the child and opens no service." />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its findings can be read and not changed.</p>}

    <Section title="Evaluation team" name="team" kind="evaluation_team_plan" area={data.team} {...common}
      isRecorded={saved => saved !== null} show={saved => saved && <TeamView record={saved} />}
      form={version => <TeamForm key={version.id} candidates={data.candidates} busy={busy}
        onSubmit={content => record('/team', version.id, content, 'The team was recorded.')} />} />

    <Section title="Language and access" name="access" kind="evaluation_access_plan" area={data.access} {...common}
      isRecorded={saved => saved !== null} show={saved => saved && <AccessView record={saved} />}
      form={version => teamId
        ? <AccessForm key={version.id} busy={busy}
          onSubmit={content => record('/access', version.id, { teamDocumentId: teamId, ...content }, 'Language and access were recorded.')} />
        : <p>Record the evaluation team first.</p>} />

    <Section title="Family's choice about the family assessment" name="familyChoice" kind="mde_family_assessment" area={data.familyChoice} {...common}
      isRecorded={saved => saved !== null} show={saved => saved && <ChoiceView record={saved} />}
      form={version => <FamilyChoiceForm key={version.id} busy={busy}
        onSubmit={content => record('/family-choice', version.id, content, "The family's choice was recorded.")} />} />

    <Section title="Five domains" name="domains" kind="mde_report" area={data.report} {...common}
      isRecorded={saved => saved.domains.length === 5} show={saved => <ItemsView labels={domains} records={saved.domains} />}
      form={version => <ItemsForm key={version.id} id="domain" busy={busy} submit="Record the domains"
        missing={missing(domains, version.record.domains)}
        onSubmit={items => record('/domains', version.id, { items }, 'The domains were recorded.')} />} />

    <Section title="Where the findings come from" name="sources" kind="mde_report" area={data.report} {...common}
      isRecorded={saved => saved.sources.length === 4} show={saved => <ItemsView labels={sources} records={saved.sources} />}
      form={version => <ItemsForm key={version.id} id="source" busy={busy} submit="Record the sources"
        missing={missing(sources, version.record.sources)}
        onSubmit={items => record('/sources', version.id, { items }, 'The sources were recorded.')} />} />

    <Section title="Conclusion of the team" name="conclusion" kind="mde_report" area={data.report} {...common}
      isRecorded={saved => saved.conclusion !== null} show={saved => saved.conclusion && <ConclusionView record={saved.conclusion} />}
      form={version => teamId
        ? <ConclusionForm key={version.id} busy={busy}
          onSubmit={content => record('/conclusion', version.id, { teamDocumentId: teamId, ...content }, 'The conclusion was recorded.')} />
        : <p>Record the evaluation team first.</p>} />
  </>;
}

const missing = (labels: Record<string, string>, records: ItemRecord[]) =>
  Object.entries(labels).filter(([name]) => !records.some(record => record.name === name));

// One part of the evaluation, read from the newest version of its document. Earlier versions stay readable.
function Section<T extends TeamRecord | AccessRecord | ChoiceRecord | ReportRecord | null>({ title, name, kind, area, actorId, packetPath,
  isRecorded, show, form }: {
  title: string; name: string; kind: PacketKind; area: Area<T>; actorId: string; packetPath: string;
  isRecorded: (record: T) => boolean; show: (record: T) => ReactNode; form: (version: Version<T>) => ReactNode;
}) {
  const current = area.versions.at(0);
  const label = packetLabels[kind];
  const earlier = area.versions.slice(1).map(version => ({ version, shown: version.status === 'verified' && show(version.record) }))
    .filter(entry => entry.shown);
  const packet = <Link to={packetPath}>evaluation packet</Link>;

  function state() {
    if (area.restricted) return <p>Hidden: needs consent access. An administrator can grant the Consent assignment on this case.</p>;
    if (!current) return <p>Not recorded. First file the document “{label}” in the {packet}.</p>;
    if (current.status === 'waiting') return <p>Not recorded. A supervisor must first verify the document “{label}” in the {packet}.</p>;
    if (current.status === 'rejected') return <p>Not recorded. The document “{label}” is not usable. File a new version in the {packet}.</p>;
    return <>
      {!current.reviewerCurrent && <p role="alert">The supervisor who verified the document lost access to the case. An administrator can
        grant it again, or a new version is needed.</p>}
      {show(current.record)}
      {!isRecorded(current.record) && (current.canRecord ? form(current) : <p>Not recorded. {current.verifiedBy === actorId
        ? 'You cannot record this. The case may be closed, or you belong to the evaluation team.'
        : `Only ${current.verifiedBy}, who verified the document, can record this.`}</p>)}
    </>;
  }

  return <section className="panel" data-finding={name}>
    <h2>{title}</h2>
    {state()}
    {earlier.length > 0 && <details>
      <summary>Earlier versions: {title.toLowerCase()}</summary>
      {earlier.map(({ version, shown }) => <div key={version.id}>
        <h3>Document filed on {time(version.filedAt)}</h3>
        {shown}
      </div>)}
    </details>}
  </section>;
}

const Source = ({ record }: { record: { finding: string; by: string; at: string } }) =>
  <p className="muted">Recorded by {record.by}, {time(record.at)}: {record.finding}</p>;

function TeamView({ record }: { record: TeamRecord }) {
  return <>
    <ul>{record.members.map(member => <li key={member.accountId}>
      <strong>{member.accountId}</strong>, {disciplines[member.discipline] ?? member.discipline}. Qualification: {member.qualification}</li>)}</ul>
    <Source record={record} />
    {!record.current && <p role="alert">This team no longer counts, because the plan, a member or their access changed. File a new version of the
      team plan, then record the team again.</p>}
  </>;
}

function AccessView({ record }: { record: AccessRecord }) {
  const { plan } = record;
  const rows: [string, string, string][] = [
    ['Language of the family', plan.preferredLanguage || 'The plan does not say', plan.languageReference],
    ['Language of the evaluation', plan.evaluationLanguage || 'The plan does not say', plan.languageReference],
    ['Interpreter', arrangements[plan.interpreterStatus], plan.interpreterReference],
    ['Specialist', arrangements[plan.specialistStatus], plan.specialistReference],
    ['Can take place as planned', feasibilities[plan.feasibilityStatus], plan.feasibilityReference]
  ];
  return <>
    <ul>{rows.map(([label, value, place]) => <li key={label}><strong>{label}:</strong> {value}{place && ` (${place})`}</li>)}</ul>
    <Source record={record} />
    {!record.teamCurrent && <p role="alert">This belongs to an earlier team. File a new version of the language and access plan, then record it again.</p>}
  </>;
}

const ChoiceView = ({ record }: { record: ChoiceRecord }) => <>
  <p><strong>{choices[record.choice]}</strong></p>
  <Source record={record} />
</>;

function ItemsView({ labels, records }: { labels: Record<string, string>; records: ItemRecord[] }) {
  if (records.length === 0) return null;
  const saved = new Set(records.map(record => `${record.by}, ${time(record.at)}`));
  return <><ul>{Object.entries(labels).flatMap(([name, label]) => records.filter(record => record.name === name).map(record => <li key={name}>
    <strong>{label}: {dispositions[record.disposition]}.</strong> {record.finding}
    {record.instrument && ` Instrument: ${record.instrument}, unit: ${record.unit}.`}
  </li>))}</ul>
    <p className="muted">Recorded by {[...saved].join('; ')}</p></>;
}

const ConclusionView = ({ record }: { record: ConclusionRecord }) => <>
  <p><strong>{record.outcome ? outcomes[record.outcome] : 'Recorded without an outcome'}.</strong> {support[record.disposition]}.</p>
  <Source record={record} />
  {!record.teamCurrent && <p role="alert">The team changed after this conclusion. A new version of the report is needed.</p>}
  <p className="muted">This starts no service and no authorization. They follow only from the signed family plan.</p>
</>;
