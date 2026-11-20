import { useState, type FormEvent } from "react";
import { Link, useSearchParams } from "react-router-dom";
import { api, refreshCsrf } from "../api";
import { ErrorBox } from "../components";

/** Opened from the invite / password-reset link: #/invite?uid=…&token=… */
export function InvitePage() {
  const [params] = useSearchParams();
  const uid = params.get("uid") ?? "";
  const token = params.get("token") ?? "";
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(false);
  const [error, setError] = useState<unknown>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (password !== confirm) {
      setError(new Error("mismatch"));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await refreshCsrf();
      await api("/auth/invite/accept", "POST", { user_id: uid, token, password });
      setDone(true);
    } catch (err) {
      setError(err);
    } finally {
      setBusy(false);
    }
  }

  if (!uid || !token) {
    return (
      <div className="auth-page">
        <div className="card auth-card">
          <h1>Invalid link</h1>
          <p>Ask CarInterior.pk for a new invite link.</p>
        </div>
      </div>
    );
  }

  return (
    <div className="auth-page">
      {done ? (
        <div className="card auth-card">
          <h1>Password set</h1>
          <p>You can now sign in.</p>
          <Link className="btn primary block" to="/login">
            Go to sign in
          </Link>
        </div>
      ) : (
        <form className="card auth-card" onSubmit={submit}>
          <h1>Set your password</h1>
          <p className="muted small">At least 12 characters. A short sentence is easy to remember and hard to guess.</p>
          <label>
            New password
            <input type="password" autoComplete="new-password" minLength={12} value={password} onChange={(e) => setPassword(e.target.value)} required />
          </label>
          <label>
            Repeat password
            <input type="password" autoComplete="new-password" minLength={12} value={confirm} onChange={(e) => setConfirm(e.target.value)} required />
          </label>
          {error instanceof Error && error.message === "mismatch" ? <p className="error">The passwords don't match.</p> : <ErrorBox error={error} />}
          <button className="btn primary block" disabled={busy}>
            {busy ? "Saving…" : "Set password"}
          </button>
        </form>
      )}
    </div>
  );
}
