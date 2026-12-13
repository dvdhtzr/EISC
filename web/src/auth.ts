export interface Session {
  actorId: string;
  agencyId: string;
  roles: string[];
  csrfToken: string;
  aiEnabled: boolean;
  dataMode: 'synthetic' | 'live' | 'unclassified';
}

export class ApiError extends Error {
  constructor(public readonly status: number) {
    super(`Request failed (${status})`);
  }
}

export async function browserRequest<T>(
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

  if (options.method === 'POST') {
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
      ? JSON.stringify(options.body ?? {})
      : undefined
  });

  if (!response.ok) {
    throw new ApiError(response.status);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return await response.json() as T;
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
