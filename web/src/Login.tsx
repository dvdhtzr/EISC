import { useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest, readSession } from './auth';
import type { Session } from './auth';
import AccountSetup from './AccountSetup';

interface Props {
  onAuthenticated: (session: Session) => void;
}

export default function Login({ onAuthenticated }: Props) {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [challenge, setChallenge] = useState<string | null>(null);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [settingUp, setSettingUp] = useState(false);
  const [notice, setNotice] = useState('');

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();

    if (busy) return;

    setBusy(true);
    setError('');
    setNotice('');

    try {
      if (!challenge) {
        const result = await browserRequest<{
          challengeToken: string;
        }>('/api/auth/password', {
          method: 'POST',
          body: { username, password }
        });

        if (!result.challengeToken) {
          throw new Error('Missing challenge');
        }

        if (result.challengeToken === 'demo-complete') {
          const session = await readSession();
          if (!session) throw new Error('Session unavailable');
          onAuthenticated(session);
          return;
        }

        setChallenge(result.challengeToken);
      } else {
        await browserRequest('/api/auth/mfa', {
          method: 'POST',
          body: { challengeToken: challenge, code }
        });

        const session = await readSession();

        if (!session) {
          throw new Error('Session unavailable');
        }

        onAuthenticated(session);
      }
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 429) {
        setError('Too many requests. Please try again shortly.');
      } else if (
        failure instanceof ApiError && failure.status === 401
      ) {
        setError(challenge
          ? 'Verification failed or expired. Please sign in again.'
          : 'Sign-in failed. Check your credentials and try again.');
      } else if (
        failure instanceof ApiError && failure.status === 409
      ) {
        try {
          const current = await readSession();
          if (current) {
            onAuthenticated(current);
            return;
          }
        } catch {
          // Report a generic error without exposing credentials.
        }
        setError('An existing session could not be restored.');
      } else {
        setError('The local service is unavailable. Please try again.');
      }

      if (challenge) setChallenge(null);
    } finally {
      setPassword('');
      setCode('');
      setBusy(false);
    }
  }

  if (settingUp) return <AccountSetup onFinished={(message = '') => {
    setNotice(message);
    setSettingUp(false);
  }} />;

  return (
    <main className="login-page">
      <section className="login-card" aria-labelledby="login-title">
        <div className="brand-mark">EI</div>
        <p className="eyebrow">EARLY INTERVENTION</p>
        <h1 id="login-title">
          {challenge ? 'Verify your identity' : 'Welcome to EISC'}
        </h1>
        <p className="muted">
          {challenge
            ? 'Enter the current code from your authenticator app.'
            : 'Sign in to your agency workspace.'}
        </p>

        <form onSubmit={submit}>
          {error && <div className="error-message" role="alert">{error}</div>}
          {notice && <div className="notice" role="status">{notice}</div>}

          {!challenge ? (
            <>
              <label htmlFor="username">Username</label>
              <input id="username" value={username}
                onChange={e => setUsername(e.target.value)}
                autoComplete="username" required maxLength={128}
                autoFocus disabled={busy} />

              <label htmlFor="password">Password</label>
              <input id="password" type="password" value={password}
                onChange={e => setPassword(e.target.value)}
                autoComplete="current-password" required
                maxLength={1024} disabled={busy} />
            </>
          ) : (
            <>
              <label htmlFor="otp">Verification code</label>
              <input key="otp" id="otp" value={code}
                onChange={e => setCode(e.target.value.replace(/[^0-9]/g, '').slice(0, 6))}
                inputMode="numeric" autoComplete="one-time-code"
                pattern="[0-9]{6}" maxLength={6}
                autoFocus required disabled={busy} />
            </>
          )}

          <button className="primary-button" type="submit" disabled={busy}>
            {busy ? 'Please wait...' : challenge ? 'Verify and sign in' : 'Continue'}
          </button>

          {!challenge && (
            <button className="text-button" type="button" disabled={busy}
              onClick={() => { setError(''); setPassword(''); setSettingUp(true); }}>
              Set up a new or reset account
            </button>
          )}

          {challenge && (
            <button className="text-button" type="button" disabled={busy}
              onClick={() => {
                setChallenge(null);
                setCode('');
                setError('');
              }}>
              Back to sign-in
            </button>
          )}
        </form>

        <footer>Secure local access &middot; Authorized personnel only</footer>
      </section>
    </main>
  );
}
