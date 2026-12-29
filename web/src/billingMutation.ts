import { useEffect, useRef, useState } from 'react';
import { ApiError, browserRequest, recoveryAcknowledged } from './auth';
import { billingPath } from './billing';
import { rejectionMessage } from './rejections';
import type { BillingOperation, BillingResult } from './billing';

export interface BillingActionBody {
  evidenceId?: string; newLineId?: string; reason?: string;
  approvalId?: string; transferAction?: string; attemptId?: string; destination?: string;
}

interface Pending {
  lineId: string; operation: BillingOperation;
  revision: number; key: string; body: BillingActionBody;
  uncertain: boolean;
}

export function useBillingMutation(
  csrf: string, onRefresh: () => void, onSessionExpired: () => void
) {
  const [pending, setPending] = useState<Pending | null>(null);
  const [busy, setBusy] = useState(false);
  const [canEdit, setCanEdit] = useState(false);
  const [message, setMessage] = useState('');
  const [result, setResult] = useState<BillingResult | null>(null);
  const locked = useRef(false);

  useEffect(() => {
    if (!pending) return;

    const acknowledged = (event: Event) => {
      const detail = (event as CustomEvent<{ key: string }>).detail;
      if (detail?.key !== pending.key) return;
      setPending(null);
      setCanEdit(false);
    };

    window.addEventListener(recoveryAcknowledged, acknowledged);
    return () => window.removeEventListener(recoveryAcknowledged, acknowledged);
  }, [pending]);

  async function send(request: Pending) {
    if (locked.current) return;
    locked.current = true;
    setBusy(true);
    setCanEdit(false);
    setPending(request);
    setResult(null);
    setMessage('');

    try {
      const response = await browserRequest<BillingResult>(
        `${billingPath(request.lineId)}/${request.operation}`, {
          method: 'POST', body: request.body, csrf,
          write: { key: request.key, version: String(request.revision) }
        });

      setPending(null);
      setResult(response);
      setMessage(response.outcome === 'Applied'
        ? `Recorded result: ${response.line.state}.`
        : `Review required: ${response.reason ?? response.outcome}.`);
      onRefresh();
    } catch (error) {
      const status = error instanceof ApiError ? error.status : 0;
      const rejected = [400, 403, 409, 428].includes(status);
      const uncertain = request.uncertain || !rejected;

      setPending({ ...request, uncertain });
      setCanEdit(rejected && !uncertain);

      setMessage(uncertain
        ? 'Outcome not confirmed. Retry the identical request; do not start a replacement.'
        : rejectionMessage(error as ApiError));

      if (status === 409) onRefresh();
      if (status === 401) onSessionExpired();
    } finally {
      locked.current = false;
      setBusy(false);
    }
  }

  function begin(lineId: string, operation: BillingOperation,
    revision: number, body: BillingActionBody) {
    if (pending || locked.current) return;
    const key = crypto.randomUUID();
    const requestBody = operation === 'correct'
      ? { ...body, newLineId: `correction-${key}` }
      : { ...body };

    void send({ lineId, operation, revision, key,
      body: requestBody, uncertain: false });
  }

  function retry() {
    if (pending) void send(pending);
  }

  function editRejected() {
    if (!busy && canEdit && pending && !pending.uncertain) {
      setPending(null);
      setCanEdit(false);
      setMessage('Rejected request cleared. Review the current line before submitting.');
      onRefresh();
    }
  }

  return { pending, busy, canEdit, message, result, begin, retry, editRejected };
}
