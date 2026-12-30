import { useRef, useState } from 'react';
import { ApiError, browserRequest } from './auth';
import type { Session } from './auth';
import { rejectionReason } from './rejections';

// Saves for pages that show one record of a case. A repeated save sends the
// same ID until the server answers, so it is stored once.
export function useCaseSaves<T>(root: string, session: Session, onSessionExpired: () => void, onSaved: (data: T) => void) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const retained = useRef<{ content: string; id: string } | null>(null);

  function clear() {
    setError('');
    setNotice('');
  }

  async function run(work: () => Promise<void>, done: string, uncertain: string) {
    if (busy) return;
    setBusy(true);
    clear();
    try {
      await work();
      setNotice(done);
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409, 413].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code) || (
        status === 403 ? 'Not allowed. Your assignment may have ended, or another person must decide.'
          : status === 400 ? 'Some entries were not accepted. Check the dates and the text.' : uncertain));
    } finally {
      setBusy(false);
    }
  }

  function save(path: string, content: unknown, body: (id: string) => unknown, done: string) {
    const key = JSON.stringify([path, content]);
    if (retained.current?.content !== key)
      retained.current = { content: key, id: crypto.randomUUID().replaceAll('-', '') };
    const id = retained.current.id;
    void run(async () => {
      const data = await browserRequest<T>(root + path, { method: 'POST', csrf: session.csrfToken, body: body(id) });
      retained.current = null;
      onSaved(data);
    }, done, 'The outcome is uncertain. Choose the same action again. It is saved only once.');
  }

  return { busy, error, notice, setError, clear, run, save };
}
