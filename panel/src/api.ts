// Same-origin calls to the ASP.NET Core API. The session is an HttpOnly cookie; every
// state-changing call carries the antiforgery token from GET /api/v1/auth/csrf.

let csrfToken = "";

export class ApiError extends Error {
  constructor(
    public status: number,
    public code: string,
    public data: Record<string, unknown> = {},
  ) {
    super(code);
  }
}

export async function refreshCsrf(): Promise<void> {
  const res = await fetch("/api/v1/auth/csrf", { credentials: "same-origin", cache: "no-store" });
  const data = (await res.json()) as { token?: string };
  csrfToken = data.token ?? "";
}

type Method = "GET" | "POST" | "PUT";

async function send(path: string, method: Method, body: unknown): Promise<Response> {
  const headers: Record<string, string> = {};
  if (method !== "GET") {
    headers["Content-Type"] = "application/json";
    headers["X-CSRF-TOKEN"] = csrfToken;
  }
  return fetch("/api/v1" + path, {
    method,
    headers,
    credentials: "same-origin",
    cache: "no-store",
    body: method === "GET" ? undefined : JSON.stringify(body ?? {}),
  });
}

export async function api<T = Record<string, unknown>>(path: string, method: Method = "GET", body?: unknown): Promise<T> {
  if (method !== "GET" && !csrfToken) await refreshCsrf();
  let res = await send(path, method, body);
  if (res.status === 400 && method !== "GET") {
    const peek = (await res.clone().json().catch(() => ({}))) as { error?: string };
    if (peek.error === "csrf_failed") {
      // Token belongs to the previous identity (e.g. after login/logout): refresh once and retry.
      await refreshCsrf();
      res = await send(path, method, body);
    }
  }
  const data = (await res.json().catch(() => ({}))) as Record<string, unknown>;
  if (!res.ok || data.ok === false) {
    throw new ApiError(res.status, typeof data.error === "string" ? data.error : "server_error", data);
  }
  return data as T;
}

const messages: Record<string, string> = {
  invalid_login: "Email or password is wrong. After 5 wrong tries, sign-in is paused for 15 minutes.",
  setup_first: "Start the setup again.",
  locked_out: "Too many attempts. This account is locked for 15 minutes.",
  code_required: "Enter the 6-digit code from your authenticator app.",
  invalid_code: "That code is wrong or expired.",
  csrf_failed: "Your session changed. Please try again.",
  invalid_or_expired_link: "This link is invalid or has expired. Ask the owner for a new one.",
  weak_password: "Choose a longer password (at least 12 characters).",
  mfa_required: "Sign in again with your authenticator code first.",
  server_error: "Something went wrong. Please try again.",
};

export function errorText(e: unknown): string {
  if (e instanceof ApiError) {
    if (e.status === 401 && !(e.code in messages)) return "Please sign in again.";
    if (e.status === 403) return messages[e.code] ?? "You don't have access to this.";
    const detail = e.data.detail;
    if (Array.isArray(detail) && detail.length > 0) return detail.join(" ");
    return messages[e.code] ?? e.code;
  }
  return "Network problem. Check your connection and try again.";
}

export const rs = (n: number | undefined | null) => "Rs " + (n ?? 0).toLocaleString("en-PK");

export function pkTime(iso: string | null | undefined): string {
  if (!iso) return "";
  return new Date(iso).toLocaleString("en-PK", {
    timeZone: "Asia/Karachi",
    day: "2-digit",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
  });
}
