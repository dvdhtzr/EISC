import { useCallback, useEffect, useState } from 'react';
import { Link, NavLink, Outlet, useMatch } from 'react-router-dom';
import Login from './Login';
import RecoveryBoundary from './RecoveryBoundary';
import { browserRequest, readSession, roleLabel } from './auth';
import type { Session } from './auth';
import './workspace.css';

export default function App() {
  const coordinatorRoute = useMatch('/cases/:caseId/coordinator');
  const [session, setSession] = useState<Session | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);
  const [signingOut, setSigningOut] = useState(false);

  useEffect(() => {
    const controller = new AbortController();

    setLoading(true);
    setError('');

    readSession(controller.signal)
      .then(value => {
        if (!controller.signal.aborted) setSession(value);
      })
      .catch(() => {
        if (!controller.signal.aborted) {
          setError('Unable to connect to the local agency service.');
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });

    return () => controller.abort();
  }, [retry]);

  const onSessionExpired = useCallback(() => {
    setSession(null);
    setError('');
  }, []);

  async function signOut() {
    if (!session || signingOut) return;

    setSigningOut(true);
    setError('');

    try {
      await browserRequest('/api/auth/logout', {
        method: 'POST',
        csrf: session.csrfToken
      });

      setSession(null);
    } catch {
      try {
        const current = await readSession();
        setSession(current);

        if (current) {
          setError('Sign-out could not be confirmed. Please retry.');
        }
      } catch {
        setError('Sign-out could not be confirmed. Please retry.');
      }
    } finally {
      setSigningOut(false);
    }
  }

  if (loading) {
    return <main className="center-page" role="status">
      Restoring your workspace...
    </main>;
  }

  if (!session && error) {
    return <main className="center-page">
      <section className="login-card">
        <h1>Connection unavailable</h1>
        <p role="alert">{error}</p>
        <button className="primary-button"
          onClick={() => setRetry(value => value + 1)}>Try again</button>
      </section>
    </main>;
  }

  if (!session) {
    return <Login onAuthenticated={value => {
      setError('');
      setSession(value);
    }} />;
  }

  const modeLabel = session.dataMode === 'synthetic'
    ? 'SYNTHETIC'
    : session.dataMode === 'live'
      ? 'LIVE DATA'
      : 'DATA MODE UNCLASSIFIED';

  return (
    <div className="workspace">
      <a className="skip-link" href="#main-content">Skip to content</a>

      <header className="topbar">
        <Link className="brand" to="/queue">
          <span className="brand-symbol">EI</span>
          <span>EISC</span>
        </Link>

        <div className="agency-context">
          <span>Agency {session.agencyId}</span>
          <span className="status-pill">{modeLabel}</span>
          <span className="status-pill">
            AI {session.aiEnabled ? 'ON' : 'OFF'}
          </span>
        </div>
      </header>

      <aside className="sidebar">
        <div>
          <p className="eyebrow">WORKSPACE</p>
          <nav aria-label="Workspace">
            <NavLink to="/queue">Work queue</NavLink>
            {session.roles.includes('admin') &&
              <NavLink to="/admin/accounts">Accounts</NavLink>}
            {session.roles.includes('admin') &&
              <NavLink to="/admin/emergency">Emergency grants</NavLink>}
            {session.roles.includes('admin') &&
              <NavLink to="/admin/assignments">Case assignments</NavLink>}
            {session.roles.includes('coordinator') &&
              <NavLink to="/coverage">Temporary coverage</NavLink>}
            {session.roles.includes('coordinator') &&
              <NavLink to={coordinatorRoute?.params.caseId
                ? `/cases/${encodeURIComponent(coordinatorRoute.params.caseId)}/delegated-reports`
                : '/delegated-reports'}>Delegated reports</NavLink>}
            {session.roles.includes('coordinator') &&
              <NavLink to="/emergency">Emergency access</NavLink>}
            {session.roles.includes('coordinator') && coordinatorRoute?.params.caseId &&
              <NavLink to={`/cases/${encodeURIComponent(coordinatorRoute.params.caseId)}/ai`}>
                Drafting availability
              </NavLink>}
          </nav>
        </div>

        <div className="account-panel">
          <p className="eyebrow">SIGNED IN AS</p>
          <strong>{session.actorId}</strong>
          <p className="role-summary">
            {session.roles.map(roleLabel).join(' / ')}
          </p>
          <button className="secondary-button" onClick={signOut}
            disabled={signingOut}>
            {signingOut ? 'Signing out...' : 'Sign out'}
          </button>
        </div>
      </aside>

      <main className="workspace-main" id="main-content" tabIndex={-1}>
        {error && <div className="error-message" role="alert">{error}</div>}
        <RecoveryBoundary session={session} onSessionExpired={onSessionExpired}>
          <Outlet context={{ session, onSessionExpired }} />
        </RecoveryBoundary>
      </main>
    </div>
  );
}
