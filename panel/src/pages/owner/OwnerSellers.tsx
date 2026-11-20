import { useState, type FormEvent } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api } from "../../api";
import { Card, CopyButton, ErrorBox, StatusBadge } from "../../components";
import type { SellerRow } from "../../types";

export function OwnerSellers() {
  const q = useQuery({ queryKey: ["owner", "sellers"], queryFn: () => api<{ sellers: SellerRow[] }>("/owner/sellers") });
  return (
    <>
      <h1>Sellers</h1>
      <ErrorBox error={q.error} />
      {q.data?.sellers.map((s) => <SellerCard key={s.id} seller={s} />)}
    </>
  );
}

function SellerCard({ seller }: { seller: SellerRow }) {
  const qc = useQueryClient();
  const [editing, setEditing] = useState(false);
  const [form, setForm] = useState({
    whatsapp_e164: seller.whatsapp_e164,
    email: seller.email,
    public_whatsapp: seller.public_whatsapp,
    address: seller.address,
    hours: seller.hours,
  });
  const [inviteEmail, setInviteEmail] = useState("");
  const [inviteLink, setInviteLink] = useState("");

  const refresh = () => qc.invalidateQueries({ queryKey: ["owner", "sellers"] });
  const save = useMutation({
    mutationFn: (body: object) => api(`/owner/sellers/${seller.id}`, "PUT", body),
    onSuccess: () => {
      setEditing(false);
      refresh();
    },
  });
  const invite = useMutation({
    mutationFn: (email: string) => api<{ invite_link: string }>(`/owner/sellers/${seller.id}/users`, "POST", { email }),
    onSuccess: (r) => {
      setInviteLink(r.invite_link);
      setInviteEmail("");
      refresh();
    },
  });
  const userAction = useMutation({
    mutationFn: (v: { id: string; action: "disable" | "enable" | "reinvite" }) =>
      api<{ invite_link?: string }>(`/owner/users/${v.id}/${v.action}`, "POST"),
    onSuccess: (r) => {
      if (r.invite_link) setInviteLink(r.invite_link);
      refresh();
    },
  });

  function submit(e: FormEvent) {
    e.preventDefault();
    save.mutate(form);
  }

  const missingContact = !seller.whatsapp_e164 && !seller.email;

  return (
    <Card
      title={
        <>
          {seller.name} <StatusBadge status={seller.status} />
        </>
      }
      actions={
        <button
          type="button"
          className="btn ghost small"
          disabled={save.isPending}
          onClick={() => save.mutate({ status: seller.status === "active" ? "paused" : "active" })}
        >
          {seller.status === "active" ? "Pause" : "Activate"}
        </button>
      }
    >
      <p className="muted small">
        {seller.id} · {seller.city}
        {seller.area ? `, ${seller.area}` : ""} · {seller.active_products} active product(s) · consent {seller.consent_on_file ? "on file" : "missing"}
      </p>
      {missingContact && <p className="error small">No WhatsApp or email: new-order alerts for this shop will need manual calls.</p>}

      {!editing ? (
        <>
          <p className="small">
            Order alerts: WhatsApp {seller.whatsapp_e164 || "—"} · Email {seller.email || "—"}
            <br />
            Public WhatsApp (on website): {seller.public_whatsapp || "—"}
          </p>
          <button type="button" className="btn ghost small" onClick={() => setEditing(true)}>
            Edit contact
          </button>
        </>
      ) : (
        <form onSubmit={submit}>
          <label>
            Private WhatsApp for order alerts (92XXXXXXXXXX)
            <input inputMode="numeric" value={form.whatsapp_e164} onChange={(e) => setForm({ ...form, whatsapp_e164: e.target.value })} />
          </label>
          <label>
            Private email for order alerts
            <input type="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} />
          </label>
          <label>
            Public WhatsApp shown on the website (only with the shop's consent)
            <input inputMode="numeric" value={form.public_whatsapp} onChange={(e) => setForm({ ...form, public_whatsapp: e.target.value })} />
          </label>
          <label>
            Address
            <input value={form.address} onChange={(e) => setForm({ ...form, address: e.target.value })} />
          </label>
          <label>
            Hours
            <input value={form.hours} onChange={(e) => setForm({ ...form, hours: e.target.value })} />
          </label>
          <div className="row gap">
            <button className="btn primary" disabled={save.isPending}>
              Save
            </button>
            <button type="button" className="btn ghost" onClick={() => setEditing(false)}>
              Cancel
            </button>
          </div>
        </form>
      )}
      <ErrorBox error={save.error} />

      <h3>Panel users</h3>
      <ul className="small">
        {seller.users.map((u) => (
          <li key={u.id} className="row between">
            <span>
              {u.email} {u.disabled ? <StatusBadge status="disabled" /> : !u.activated ? <StatusBadge status="invited" /> : null}
            </span>
            <span className="row gap">
              {!u.activated && (
                <button type="button" className="btn ghost small" onClick={() => userAction.mutate({ id: u.id, action: "reinvite" })}>
                  New link
                </button>
              )}
              <button
                type="button"
                className="btn ghost small"
                onClick={() => userAction.mutate({ id: u.id, action: u.disabled ? "enable" : "disable" })}
              >
                {u.disabled ? "Enable" : "Disable"}
              </button>
            </span>
          </li>
        ))}
      </ul>
      <form
        className="row gap"
        onSubmit={(e) => {
          e.preventDefault();
          if (inviteEmail.trim()) invite.mutate(inviteEmail.trim());
        }}
      >
        <input type="email" placeholder="shop@email.com" value={inviteEmail} onChange={(e) => setInviteEmail(e.target.value)} aria-label="Invite email" />
        <button className="btn" disabled={invite.isPending}>
          Invite
        </button>
      </form>
      <ErrorBox error={invite.error ?? userAction.error} />
      {inviteLink && (
        <div className="invite-box">
          <p className="small">Send this link to the shop on WhatsApp. It works once and expires in 3 days.</p>
          <code className="wrap">{inviteLink}</code>
          <CopyButton text={inviteLink} label="Copy link" />
        </div>
      )}
    </Card>
  );
}
