export class ApiError extends Error {
  status: number;
  detail?: string;
  exceptionType?: string;
  constructor(status: number, message: string, detail?: string, exceptionType?: string) {
    super(message);
    this.status = status;
    this.detail = detail;
    this.exceptionType = exceptionType;
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(path, {
    credentials: 'include',
    headers: {
      'Content-Type': 'application/json',
      ...(init?.headers ?? {}),
    },
    ...init,
  });

  if (!res.ok) {
    let msg = `${res.status} ${res.statusText}`;
    let detail: string | undefined;
    let exceptionType: string | undefined;
    try {
      const body = await res.json();
      exceptionType = typeof body?.exceptionType === 'string' ? body.exceptionType : undefined;
      detail = typeof body?.detail === 'string' ? body.detail : undefined;
      if (body?.error) msg = body.error;
      else if (body?.detail) msg = body.detail;
      else if (body?.title) msg = body.title;
      else if (Array.isArray(body?.errors)) msg = body.errors.flatMap((x: unknown) => Array.isArray(x) ? x : [x]).join(', ');
      if (exceptionType && !msg.includes(exceptionType)) {
        msg = `[${exceptionType}] ${msg}`;
      }
      if (detail && !msg.includes(detail)) {
        msg = `${msg} (${detail})`;
      }
    } catch {
      // ignore json parse failure
    }
    throw new ApiError(res.status, msg, detail, exceptionType);
  }

  return res.json() as Promise<T>;
}

export const api = {
  get: <T>(path: string) => request<T>(path),
  post: <T>(path: string, body?: unknown) =>
    request<T>(path, {
      method: 'POST',
      body: body !== undefined ? JSON.stringify(body) : undefined,
    }),
  put: <T>(path: string, body?: unknown) =>
    request<T>(path, {
      method: 'PUT',
      body: body !== undefined ? JSON.stringify(body) : undefined,
    }),
  del: <T>(path: string) =>
    request<T>(path, {
      method: 'DELETE',
    }),
};
