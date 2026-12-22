import { useState, type ReactNode } from "react";
import { NavLink, useNavigate } from "react-router-dom";
import { api, errorText } from "./api";
import { useMe, useSessionChanged } from "./auth";

const ownerNav = [
  ["/owner", "Dashboard"],
  ["/owner/orders", "Orders"],
  ["/owner/stock", "Stock"],
  ["/owner/sellers", "Sellers"],
  ["/owner/applications", "Applications"],
  ["/owner/notifications", "Alerts"],
  ["/owner/interest", "Interest"],
  ["/owner/products", "Products"],
] as const;

const sellerNav = [
  ["/seller", "My orders"],
  ["/seller/interest", "My interest"],
] as const;

export function Layout({ role, children }: { role: "owner" | "seller"; children: ReactNode }) {
  const { data: me } = useMe();
  const sessionChanged = useSessionChanged();
  const navigate = useNavigate();
  const [menuOpen, setMenuOpen] = useState(false);
  const [logoutError, setLogoutError] = useState<unknown>(null);
  const nav = role === "owner" ? ownerNav : sellerNav;

  async function logout() {
    setLogoutError(null);
    try {
      await api("/auth/logout", "POST");
    } catch (e) {
      // Only leave if the server really ended the session; otherwise say so (shared shop phones!).
      const current = await api<{ authenticated: boolean }>("/auth/me").catch(() => null);
      if (current?.authenticated !== false) {
        setLogoutError(e);
        return;
      }
    }
    await sessionChanged();
    navigate("/login", { replace: true });
  }

  return (
    <div className="shell">
      <header className="topbar">
        <button type="button" className="menu-btn" aria-expanded={menuOpen} aria-label="Menu" onClick={() => setMenuOpen(!menuOpen)}>
          ☰
        </button>
        <strong className="brand">CarInterior.pk</strong>
        <span className="muted small hide-sm">{me?.email}</span>
      </header>
      <nav className={"sidenav" + (menuOpen ? " open" : "")} onClick={() => setMenuOpen(false)}>
        {nav.map(([to, label]) => (
          <NavLink key={to} to={to} end={to === "/owner" || to === "/seller"}>
            {label}
          </NavLink>
        ))}
        <NavLink to="/account">Account</NavLink>
        <button type="button" className="link" onClick={logout}>
          Sign out
        </button>
      </nav>
      <main className="content">
        {logoutError ? (
          <p className="error" role="alert">
            Sign-out failed: {errorText(logoutError)} You are still signed in.
          </p>
        ) : null}
        {children}
      </main>
    </div>
  );
}

export function ErrorBox({ error }: { error: unknown }) {
  if (!error) return null;
  return (
    <p className="error" role="alert">
      {errorText(error)}
    </p>
  );
}

export function StatusBadge({ status }: { status: string }) {
  return <span className={"badge badge-" + status}>{status.replace("_", " ")}</span>;
}

export function Card({ title, children, actions }: { title?: ReactNode; children: ReactNode; actions?: ReactNode }) {
  return (
    <section className="card">
      {(title || actions) && (
        <div className="card-head">
          {title && <h2>{title}</h2>}
          {actions}
        </div>
      )}
      {children}
    </section>
  );
}

/** Reason prompt for cancel / return (required by the API). */
export function ReasonDialog({
  title,
  onSubmit,
  onCancel,
  busy,
  error,
}: {
  title: string;
  onSubmit: (reason: string) => void;
  onCancel: () => void;
  busy: boolean;
  error?: unknown;
}) {
  const [reason, setReason] = useState("");
  return (
    <div className="dialog-backdrop" role="dialog" aria-modal="true" aria-label={title}>
      <form
        className="dialog"
        onSubmit={(e) => {
          e.preventDefault();
          if (reason.trim()) onSubmit(reason.trim());
        }}
      >
        <h3>{title}</h3>
        <label>
          Reason
          <input value={reason} onChange={(e) => setReason(e.target.value)} maxLength={200} required autoFocus />
        </label>
        <ErrorBox error={error} />
        <div className="row gap">
          <button type="submit" className="btn danger" disabled={busy || !reason.trim()}>
            {busy ? "Saving…" : "Confirm"}
          </button>
          <button type="button" className="btn ghost" onClick={onCancel} disabled={busy}>
            Back
          </button>
        </div>
      </form>
    </div>
  );
}

export function CopyButton({ text, label = "Copy" }: { text: string; label?: string }) {
  const [done, setDone] = useState(false);
  return (
    <button
      type="button"
      className="btn ghost small"
      onClick={async () => {
        try {
          await navigator.clipboard.writeText(text);
          setDone(true);
          setTimeout(() => setDone(false), 1500);
        } catch {
          /* clipboard blocked: the text is visible to copy by hand */
        }
      }}
    >
      {done ? "Copied" : label}
    </button>
  );
}
