import { useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest } from './auth';

interface Setup { challengeToken: string; setupKey: string }

// First sign-in, or the first sign-in after an administrator's reset. The
// authenticator key is held only in this component while the page is open.
export default function AccountSetup({ onFinished }: {
  onFinished: (message?: string) => void;
}) {
  const [username, setUsername] = useState('');
  const [temporary, setTemporary] = useState('');
  const [setup, setSetup] = useState<Setup | null>(null);
  const [password, setPassword] = useState('');
  const [confirmation, setConfirmation] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy) return;

    if (setup && password !== confirmation) {
      setError('The two passwords do not match.');
      return;
    }

    setBusy(true);
    setError('');

    try {
      if (!setup) {
        setSetup(await browserRequest<Setup>('/api/auth/setup/begin', {
          method: 'POST', body: { username, temporaryPassword: temporary }
        }));
        setTemporary('');
      } else {
        await browserRequest('/api/auth/setup/complete', {
          method: 'POST',
          body: { challengeToken: setup.challengeToken, code, newPassword: password }
        });
        onFinished('Your account is ready. Sign in with your new password.');
      }
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      setCode('');
      setError(status === 429
        ? 'Too many requests. Please try again shortly.'
        : status === 400
          ? 'Choose a different password. It needs at least 15 characters and cannot be the temporary one.'
          : status === 401
            ? setup
              ? 'That code was not accepted. Try the next code. If it keeps failing, start again.'
              : 'Setup is not available. Check the username and temporary password, or ask your administrator for a new one.'
            : 'The local service is unavailable. Please try again.');
    } finally {
      setBusy(false);
    }
  }

  return <main className="login-page">
    <section className="login-card" aria-labelledby="setup-title">
      <div className="brand-mark">EI</div>
      <p className="eyebrow">EARLY INTERVENTION</p>
      <h1 id="setup-title">{setup ? 'Secure your account' : 'Set up your account'}</h1>
      <p className="muted">{setup
        ? 'Add this key to your authenticator app, then choose your own password.'
        : 'Use the temporary password from your administrator.'}</p>

      <form onSubmit={submit}>
        {error && <div className="error-message" role="alert">{error}</div>}

        {!setup ? <>
          <label htmlFor="setup-username">Username</label>
          <input id="setup-username" value={username} autoComplete="username"
            required maxLength={128} autoFocus disabled={busy}
            onChange={event => setUsername(event.target.value)} />
          <label htmlFor="setup-temporary">Temporary password</label>
          <input id="setup-temporary" type="password" value={temporary}
            autoComplete="off" required maxLength={1024} disabled={busy}
            onChange={event => setTemporary(event.target.value)} />
        </> : <>
          <p className="setup-key"><strong>Setup key</strong>
            <code>{setup.setupKey.match(/.{1,4}/g)?.join(' ')}</code>
            <small>Time-based, 6 digits. It is shown only now, so do not share or save it.</small></p>
          <label htmlFor="setup-code">Code from your authenticator app</label>
          <input id="setup-code" value={code} inputMode="numeric"
            autoComplete="one-time-code" pattern="[0-9]{6}" maxLength={6}
            required autoFocus disabled={busy}
            onChange={event => setCode(event.target.value.replace(/[^0-9]/g, '').slice(0, 6))} />
          <label htmlFor="setup-password">New password (at least 15 characters)</label>
          <input id="setup-password" type="password" value={password}
            autoComplete="new-password" required minLength={15} maxLength={1024}
            disabled={busy} onChange={event => setPassword(event.target.value)} />
          <label htmlFor="setup-confirmation">Repeat the new password</label>
          <input id="setup-confirmation" type="password" value={confirmation}
            autoComplete="new-password" required maxLength={1024}
            disabled={busy} onChange={event => setConfirmation(event.target.value)} />
        </>}

        <button className="primary-button" type="submit" disabled={busy}>
          {busy ? 'Please wait...' : setup ? 'Finish setup' : 'Continue'}
        </button>
        <button className="text-button" type="button" disabled={busy}
          onClick={() => onFinished()}>Back to sign-in</button>
      </form>
    </section>
  </main>;
}
