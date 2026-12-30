export interface Session {
  actorId: string;
  agencyId: string;
  roles: string[];
  csrfToken: string;
  aiEnabled: boolean;
  dataMode: 'synthetic' | 'live' | 'unclassified';
}

export interface Installation {
  demoMode: boolean;
  dataMode: Session['dataMode'];
}

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly code?: string
  ) {
    super(`Request failed (${status})`);
  }
}

// Returned only by a Demo Mode API whose local database is not ready.
const demoSetupMessages: Record<string,string> = {
  demo_seed_missing:
    'The demo database does not contain the DEMO-001 seed. Run deploy\\windows-native\\Initialize-EiscDemoDatabase.ps1, then try again.',
  demo_account_inactive:
    'DEMO-001 is seeded, but its synthetic coordinator is not activated. Run deploy\\windows-native\\Initialize-EiscDemoDatabase.ps1, then try again.'
};

export function demoSetupMessage(failure: unknown): string | undefined {
  return failure instanceof ApiError && failure.code
    ? demoSetupMessages[failure.code] : undefined;
}

async function readErrorCode(
  response: Response
): Promise<string | undefined> {
  try {
    const body: unknown = await response.json();
    const code = (body as { code?: unknown } | null)?.code;
    return typeof code === 'string' ? code : undefined;
  } catch {
    // Many rejections deliberately have no response body.
    return undefined;
  }
}

async function sendBrowserRequest<T>(
  path: string,
  options: {
    method?: 'GET' | 'POST';
    body?: unknown;
    csrf?: string;
    write?: { key: string; version: string };
    signal?: AbortSignal;
  } = {}
): Promise<T> {
  if (!path.startsWith('/api/') || path.includes('\\')) {
    throw new Error('Invalid local API path');
  }

  const headers: Record<string, string> = {
    'X-EISC-Request': 'browser',
    Accept: 'application/json'
  };

  // The browser itself writes the content type of a form with a file.
  const form = options.body instanceof FormData ? options.body : null;

  if (options.method === 'POST' && !form) {
    headers['Content-Type'] = 'application/json';
  }

  if (options.write) {
    headers['Idempotency-Key'] = options.write.key;
    headers['If-Match'] = `"${options.write.version}"`;
  }

  if (options.csrf) {
    headers['X-EISC-CSRF'] = options.csrf;
  }

  const response = await fetch(path, {
    method: options.method ?? 'GET',
    headers,
    credentials: 'same-origin',
    cache: 'no-store',
    redirect: 'error',
    mode: 'same-origin',
    signal: options.signal,
    body: options.method === 'POST'
      ? form ?? JSON.stringify(options.body ?? {})
      : undefined
  });

  if (!response.ok) {
    throw new ApiError(response.status, await readErrorCode(response));
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return await response.json() as T;
}

// Saves one file of a protected answer. The page address never holds it.
export async function downloadFile(path: string, name: string): Promise<void> {
  if (!path.startsWith('/api/') || path.includes('\\')) {
    throw new Error('Invalid local API path');
  }

  const response = await fetch(path, {
    headers: { 'X-EISC-Request': 'browser' },
    credentials: 'same-origin',
    cache: 'no-store',
    redirect: 'error',
    mode: 'same-origin'
  });

  if (!response.ok) {
    throw new ApiError(response.status, await readErrorCode(response));
  }

  const address = URL.createObjectURL(await response.blob());
  const link = document.createElement('a');
  link.href = address;
  link.download = name;
  link.click();
  // The browser reads the address after the click returns.
  window.setTimeout(() => URL.revokeObjectURL(address), 60_000);
}

export const recoveryPath = '/api/workspace/recovery';
export const recoveryChanged = 'eisc-recovery-changed';
export const recoveryAcknowledged = 'eisc-recovery-acknowledged';

export interface RecoveryEntry {
  requestKey: string;
  path: string;
  expectedVersion: string;
  state: 'prepared' | 'attempted' | 'confirmed' | 'rejected';
  attempts: number;
  statusCode: number | null;
  createdAt: string;
}

// The recovery record keeps only the status of a rejection. The reason is
// remembered here until the coordinator acknowledges it.
let lastRejection: { key: string; code: string } | null = null;

export function rejectionCode(requestKey: string): string | null {
  return lastRejection?.key === requestKey ? lastRejection.code : null;
}

export interface RecoverySnapshot {
  pending: RecoveryEntry | null;
}

type RequestOptions =
  NonNullable<Parameters<typeof sendBrowserRequest>[1]>;

export function isDelegatedReportPath(path: string): boolean {
  return /^\/api\/workspace\/cases\/[^/]+\/temporary-coverage\/[^/]+\/tasks\/[^/]+\/report$/.test(path);
}

export function isDelegatedHandoffPath(path: string): boolean {
  return /^\/api\/workspace\/cases\/[^/]+\/delegated-reports\/[0-9a-f]{32}\/handoff$/.test(path);
}

export function isDelegatedFollowupPath(path: string): boolean {
  return /^\/api\/workspace\/cases\/[^/]+\/delegated-reports\/[0-9a-f]{32}\/followup\/(link|reconcile)$/.test(path);
}

export function isRecoverableMutation(path: string): boolean {
  return isDelegatedReportPath(path) || isDelegatedHandoffPath(path) || isDelegatedFollowupPath(path)
    || /^\/api\/workspace\/cases\/[^/]+\/(contacts|health-followup|referral-exception|referral-exception-source)$/.test(path)
    || /^\/api\/workspace\/cases\/[^/]+\/supervision\/(coverage|reassignment|coverage\/[0-9a-f]{32}\/end)$/.test(path)
    || /^\/api\/workspace\/cases\/[^/]+\/services\/[^/]+\/first-visit-task$/.test(path)
    || /^\/api\/workspace\/cases\/[^/]+\/closing\/(plan|notification|closure)$/.test(path)
    || /^\/api\/workspace\/cases\/[^/]+\/evaluation\/(claim|complete)$/.test(path)
    || /^\/api\/workspace\/cases\/[^/]+\/services\/[^/]+\/staffing\/(preferences|report|delivery|timing|outreach)$/.test(path)
    || /^\/api\/workspace\/cases\/[^/]+\/staffing\/monitoring$/.test(path)
    || /^\/api\/workspace\/cases\/[^/]+\/tasks\/[^/]+\/(completion-evidence|close)$/.test(path)
    || /^\/api\/workspace\/billing\/lines\/[^/]+\/(refresh|validate|hold|release|correct|submit|post_payment|reconcile|transfer|reverse|close)$/.test(path)
    || /^\/api\/workspace\/billing\/cases\/[^/]+\/services\/[^/]+\/days\/\d{4}-\d{2}-\d{2}$/.test(path)
    || /^\/api\/workspace\/cases\/[^/]+\/billing-review\/decisions$/.test(path);
}

export async function browserRequest<T>(
  path: string, options: RequestOptions = {}
): Promise<T> {
  if (options.method !== 'POST' || !isRecoverableMutation(path)) {
    return sendBrowserRequest<T>(path, options);
  }

  if (!options.write || !options.csrf) {
    throw new Error('Authenticated mutation identity required.');
  }

  const write = { ...options.write };

  try {
    const prepared = await sendBrowserRequest<RecoverySnapshot>(
      `${recoveryPath}/prepare`, {
        method: 'POST', csrf: options.csrf, write,
        body: { path, payload: options.body ?? {} },
        signal: options.signal
      });

    const pending = prepared?.pending;

    if (!pending ||
        pending.requestKey !== write.key ||
        pending.expectedVersion !== write.version ||
        pending.path !== path) {
      throw new Error('Recovery preparation could not be confirmed.');
    }

    if (pending.state !== 'prepared' && pending.state !== 'attempted') {
      throw new Error('A settled submission requires acknowledgement.');
    }

    return await sendBrowserRequest<T>(`${recoveryPath}/execute`, {
      method: 'POST', csrf: options.csrf, write,
      signal: options.signal
    });
  } catch (failure) {
    if (failure instanceof ApiError && failure.code) {
      lastRejection = { key: write.key, code: failure.code };
    }
    throw failure;
  } finally {
    window.dispatchEvent(new Event(recoveryChanged));
  }
}

export async function readSession(
  signal?: AbortSignal
): Promise<Session | null> {
  try {
    const value = await browserRequest<Session>(
      '/api/auth/session', { signal }
    );

    if (!value ||
        typeof value.actorId !== 'string' ||
        typeof value.agencyId !== 'string' ||
        !Array.isArray(value.roles) ||
        !value.roles.every(role => typeof role === 'string') ||
        typeof value.csrfToken !== 'string' ||
        typeof value.aiEnabled !== 'boolean' ||
        !['synthetic', 'live', 'unclassified'].includes(value.dataMode)) {
      throw new Error('Invalid session response');
    }

    return value;
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) {
      return null;
    }

    throw error;
  }
}

// Works without sign-in, so that the sign-in page can show it too.
export async function readInstallation(
  signal?: AbortSignal
): Promise<Installation> {
  const value = await browserRequest<Installation>(
    '/api/installation', { signal }
  );

  if (typeof value?.demoMode !== 'boolean') {
    throw new Error('Invalid installation response');
  }

  return value;
}

export function roleLabel(role: string): string {
  const labels: Record<string, string> = {
    coordinator: 'Coordinator',
    evaluator: 'Evaluator',
    supervisor: 'Supervisor',
    biller: 'Biller',
    privacy_lead: 'Privacy lead',
    admin: 'Administrator'
  };

  return labels[role] ?? role;
}
