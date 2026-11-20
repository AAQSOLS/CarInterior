import { useEffect, useState, type FormEvent } from "react";
import { Navigate, useNavigate } from "react-router-dom";
import { toDataURL } from "qrcode";
import { api } from "../api";
import { useMe, useSessionChanged } from "../auth";
import { CopyButton, ErrorBox } from "../components";

interface SetupResponse {
  shared_key: string;
  otpauth_uri: string;
}

/** Owner 2FA enrolment (required before any owner screen opens). */
export function TwoFactorSetupPage() {
  const { data: me, isLoading } = useMe();
  const sessionChanged = useSessionChanged();
  const navigate = useNavigate();
  const [setup, setSetup] = useState<SetupResponse | null>(null);
  const [qr, setQr] = useState("");
  const [code, setCode] = useState("");
  const [recovery, setRecovery] = useState<string[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);

  useEffect(() => {
    if (setup) toDataURL(setup.otpauth_uri, { margin: 1, width: 220 }).then(setQr).catch(() => setQr(""));
  }, [setup]);

  if (isLoading) return <p className="center muted">Loading…</p>;
  if (!me?.authenticated) return <Navigate to="/login" replace />;
  if (me.role !== "owner") return <Navigate to="/" replace />;
  if (me.mfa && !recovery) return <Navigate to="/owner" replace />;

  async function start() {
    setBusy(true);
    setError(null);
    try {
      setSetup(await api<SetupResponse>("/auth/2fa/setup", "POST"));
    } catch (err) {
      setError(err);
    } finally {
      setBusy(false);
    }
  }

  async function enable(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const r = await api<{ recovery_codes: string[] }>("/auth/2fa/enable", "POST", { code });
      setRecovery(r.recovery_codes);
    } catch (err) {
      setError(err);
    } finally {
      setBusy(false);
    }
  }

  if (recovery) {
    return (
      <div className="auth-page">
        <div className="card auth-card">
          <h1>2FA is on</h1>
          <p>
            Save these recovery codes somewhere safe (not on this phone). Each one works <strong>once</strong> if you lose your phone.
          </p>
          <pre className="codes">{recovery.join("\n")}</pre>
          <CopyButton text={recovery.join("\n")} label="Copy codes" />
          <button
            type="button"
            className="btn primary block"
            onClick={async () => {
              await sessionChanged();
              navigate("/owner", { replace: true });
            }}
          >
            I saved them, continue
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="auth-page">
      <div className="card auth-card">
        <h1>Set up two-factor sign-in</h1>
        <p className="muted">
          The owner account needs a code from an authenticator app (Google Authenticator, Microsoft Authenticator, Authy) on every sign-in.
        </p>
        {!setup ? (
          <button type="button" className="btn primary block" onClick={start} disabled={busy}>
            {busy ? "Preparing…" : "Start"}
          </button>
        ) : (
          <form onSubmit={enable}>
            <ol className="steps">
              <li>Open the authenticator app and add an account.</li>
              <li>Scan this code{qr ? "" : " (or type the key below)"}:</li>
            </ol>
            {qr && <img className="qr" src={qr} alt="QR code for the authenticator app" width={220} height={220} />}
            <p className="small">
              Key: <code className="key">{setup.shared_key.replace(/(.{4})/g, "$1 ").trim()}</code> <CopyButton text={setup.shared_key} />
            </p>
            <label>
              Enter the 6-digit code the app shows
              <input inputMode="numeric" autoComplete="one-time-code" pattern="[0-9 ]{6,7}" maxLength={7} value={code}
                onChange={(e) => setCode(e.target.value)} required autoFocus />
            </label>
            <button className="btn primary block" disabled={busy}>
              {busy ? "Checking…" : "Turn on 2FA"}
            </button>
          </form>
        )}
        <ErrorBox error={error} />
      </div>
    </div>
  );
}
