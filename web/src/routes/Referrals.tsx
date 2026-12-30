import { useCallback, useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { originalName } from '../documents';
import { EntryForm, ReferralDecisionForm } from '../ReferralForms';
import type { EntryFields } from '../ReferralForms';
import { referralStatus } from '../referrals';
import type { Referral, ReferralMatch, Referrals as Data } from '../referrals';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const root = '/api/workspace/referrals';
const time = (value: string) => new Date(value).toLocaleString();

export default function Referrals() {
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => role === 'coordinator' || role === 'supervisor')
    ? <Workspace key={context.session.actorId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ session, onSessionExpired }: Context) {
  const [data, setData] = useState<Data | null>(null);
  const [entering, setEntering] = useState(false);
  const { busy, error, notice, setError, clear, run, save } = useCaseSaves<Data>(root, session, onSessionExpired, saved => {
    setData(saved);
    setEntering(false);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<Data>(root));
      setError('');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError('The referrals could not be loaded.');
    }
  }, [onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  function enter(chosen: File, fields: EntryFields) {
    save('', [chosen.name, chosen.size, chosen.lastModified, fields], id => {
      const form = new FormData();
      form.append('details', JSON.stringify({ id, ...fields }));
      form.append('file', chosen, 'document');
      return form;
    }, 'The referral was saved. A supervisor who did not enter it must verify it.');
  }

  const openOriginal = (item: Referral) => {
    const name = originalName(item).replace('document', 'referral');
    void run(async () => {
      await downloadFile(`${root}/${item.id}/original`, name);
      setData(await browserRequest<Data>(root));
    }, `The original was downloaded as ${name}. Open it from your downloads.`, 'The original could not be opened. Try again.');
  };

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  return <>
    <PageHeading eyebrow="INTAKE" title="Referrals"
      description="Enter a referral. A supervisor checks who the child is, and the first coordinator admits it."
      actions={!entering && <button className="primary-button" disabled={busy} onClick={() => { clear(); setEntering(true); }}>
        Enter a referral</button>} />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {entering && <EntryForm today={data.today} busy={busy} onSubmit={enter} onCancel={() => setEntering(false)} />}

    <Panel title="Referrals in progress">
      {data.referrals.length === 0 && <EmptyState message="No referrals are waiting." />}
      {data.referrals.map(item => <article className="commitment-row" key={item.id} data-referral={item.id}>
        <h3>{item.childName}</h3>
        <p><strong>{referralStatus[item.status]}</strong>{item.coordinatorId && ` · first coordinator ${item.coordinatorId}`}</p>
        <p>Born {item.birthDate}. EI number {item.eiNumber}. Referred {item.referralDate}.</p>
        <p>Entered by {item.enteredBy}, {time(item.enteredAt)}.</p>
        {item.matches.length > 0 && <>
          <p>Similar records:</p>
          <ul>{item.matches.map(match => <li key={match.id}>{describe(match)}</li>)}</ul>
        </>}
        <div className="action-row">
          <button className="secondary-button" disabled={busy} aria-label={`Open original of the referral of ${item.childName}`}
            onClick={() => openOriginal(item)}>Open original</button>
          {item.canAdmit && <button className="primary-button" disabled={busy} aria-label={`Admit ${item.childName}`}
            onClick={() => save(`/${item.id}/admission`, item.id, () => ({}),
              `${item.childName} was admitted. The case and its deadlines are ready.`)}>Admit</button>}
          {item.caseId && item.coordinatorId === session.actorId &&
            <Link className="secondary-button" to={`/cases/${encodeURIComponent(item.caseId)}/coordinator`}
              aria-label={`Open case of ${item.childName}`}>Open case</Link>}
        </div>
        {item.caseId && <p className="muted">Case {item.caseId}</p>}
        {item.canReview && <Decision item={item}>
          <ReferralDecisionForm key={item.state} item={item} coordinators={data.coordinators} busy={busy}
            onSubmit={fields => save(`/${item.id}/reviews`, [item.state, fields], id => ({ id, state: item.state, ...fields }),
              `${item.childName}: your decision was recorded.`)} />
        </Decision>}
        {item.reviews.length > 0 && <details>
          <summary>History</summary>
          <ul>{item.reviews.map(review => <li key={review.id}>{review.decision === 'verified' ? 'Verified' : 'Put on hold'} by{' '}
            {review.by}, {time(review.at)}: {review.finding}</li>)}</ul>
        </details>}
      </article>)}
    </Panel>
  </>;
}

// Stopping an admission is rare, so it stays folded.
function Decision({ item, children }: { item: Referral; children: ReactNode }) {
  return item.status === 'verified' ? <details><summary>Stop this admission</summary>{children}</details> : <>{children}</>;
}

function describe(match: ReferralMatch) {
  const same = match.sameNumber && match.sameDetails ? 'Same EI number, name and birth date'
    : match.sameNumber ? 'Same EI number, other name or birth date' : 'Same name and birth date, other EI number';
  const record = match.kind === 'referral' ? 'another referral without a decision'
    : match.hasOpenCase ? 'a child with an open case' : 'a known child without an open case';
  return `${same}: ${match.childName}, born ${match.birthDate ?? 'unknown'}, EI number ${match.eiNumber ?? 'unknown'}, ${record}.`;
}
