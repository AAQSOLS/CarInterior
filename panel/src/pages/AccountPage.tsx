import { useState, type FormEvent } from "react";
import { api } from "../api";
import { useMe } from "../auth";
import { Card, ErrorBox } from "../components";

export function AccountPage() {
  const { data: me } = useMe();
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState("");
  const [error, setError] = useState<unknown>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setMsg("");
    try {
      await api("/auth/password", "POST", { current_password: current, new_password: next });
      setMsg("Password changed.");
      setCurrent("");
      setNext("");
    } catch (err) {
      setError(err);
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <h1>Account</h1>
      <Card title="Signed in as">
        <p>{me?.email}</p>
        <p className="muted small">
          Role: {me?.role}
          {me?.seller_id ? ` · shop ${me.seller_id}` : ""} · 2FA {me?.two_factor_enabled ? "on" : "off"}
        </p>
      </Card>
      <Card title="Change password">
        <form onSubmit={submit}>
          <label>
            Current password
            <input type="password" autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} required />
          </label>
          <label>
            New password (12+ characters)
            <input type="password" autoComplete="new-password" minLength={12} value={next} onChange={(e) => setNext(e.target.value)} required />
          </label>
          <ErrorBox error={error} />
          {msg && <p className="ok">{msg}</p>}
          <button className="btn primary" disabled={busy}>
            {busy ? "Saving…" : "Change password"}
          </button>
        </form>
      </Card>
    </>
  );
}
