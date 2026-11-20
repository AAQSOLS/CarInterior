import { useState, type FormEvent } from "react";
import { Navigate, useNavigate } from "react-router-dom";
import { ApiError, api, refreshCsrf } from "../api";
import { useMe, useSessionChanged } from "../auth";
import { ErrorBox } from "../components";
import type { Me } from "../types";

export function LoginPage() {
  const { data: me } = useMe();
  const sessionChanged = useSessionChanged();
  const navigate = useNavigate();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [recovery, setRecovery] = useState("");
  const [needsCode, setNeedsCode] = useState(false);
  const [useRecovery, setUseRecovery] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);

  if (me?.authenticated) return <Navigate to="/" replace />;

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await refreshCsrf();
      const result = await api<Me>("/auth/login", "POST", {
        email,
        password,
        code: useRecovery ? undefined : code || undefined,
        recovery_code: useRecovery ? recovery || undefined : undefined,
      });
      await sessionChanged(result);
      navigate("/", { replace: true });
    } catch (err) {
      if (err instanceof ApiError && err.data.needs_code) {
        setNeedsCode(true);
      } else {
        setError(err);
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="auth-page">
      <form className="card auth-card" onSubmit={submit}>
        <h1>CarInterior.pk panel</h1>
        <label>
          Email
          <input type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required />
        </label>
        <label>
          Password
          <input type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} required />
        </label>
        {needsCode && !useRecovery && (
          <label>
            Authenticator code
            <input inputMode="numeric" autoComplete="one-time-code" pattern="[0-9 ]{6,7}" maxLength={7} value={code}
              onChange={(e) => setCode(e.target.value)} required autoFocus />
          </label>
        )}
        {needsCode && useRecovery && (
          <label>
            Recovery code
            <input autoComplete="off" value={recovery} onChange={(e) => setRecovery(e.target.value)} required autoFocus />
          </label>
        )}
        {needsCode && (
          <button type="button" className="link small" onClick={() => setUseRecovery(!useRecovery)}>
            {useRecovery ? "Use authenticator code" : "Lost your phone? Use a recovery code"}
          </button>
        )}
        <ErrorBox error={error} />
        <button className="btn primary block" disabled={busy}>
          {busy ? "Signing in…" : "Sign in"}
        </button>
        <p className="muted small">Shop accounts are created by CarInterior.pk. Ask for an invite link if you don't have one.</p>
      </form>
    </div>
  );
}
