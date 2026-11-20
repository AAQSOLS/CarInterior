import { useState } from "react";
import { Link } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, pkTime } from "../../api";
import { Card, ErrorBox, StatusBadge } from "../../components";
import type { NotificationRow } from "../../types";

const labels: Record<string, string> = {
  wa_seller: "New order → shop",
  mail_seller: "New order → shop (email)",
  wa_owner: "New order → you",
  mail_owner: "New order → you (email)",
  alert_owner: "Alert → you",
};

export function OwnerNotifications() {
  const qc = useQueryClient();
  const [status, setStatus] = useState("");
  const q = useQuery({
    queryKey: ["owner", "notifications", status],
    queryFn: () => api<{ notifications: NotificationRow[] }>(`/owner/notifications${status ? `?status=${status}` : ""}`),
    refetchInterval: 30_000,
  });
  const act = useMutation({
    mutationFn: (v: { id: number; action: "retry" | "resolve" }) => api(`/owner/notifications/${v.id}/${v.action}`, "POST"),
    onSuccess: () => qc.invalidateQueries({ queryKey: ["owner"] }),
  });

  return (
    <>
      <div className="page-head">
        <h1>Alerts &amp; notifications</h1>
        <select value={status} onChange={(e) => setStatus(e.target.value)} aria-label="Status">
          <option value="">Not sent yet</option>
          <option value="needs_manual">Needs action</option>
          <option value="gave_up">Gave up</option>
          <option value="failed_retry">Retrying</option>
          <option value="pending">Pending</option>
          <option value="sent">Sent</option>
        </select>
      </div>
      <p className="muted small">
        "Needs action" means no WhatsApp or email could reach the shop/you. Call them, then press <em>Mark handled</em>. Fix the contact on
        the Sellers page and press <em>Retry</em> to send again.
      </p>
      <ErrorBox error={q.error ?? act.error} />
      {q.data?.notifications.length === 0 && <p className="muted">Nothing waiting. 🎉</p>}
      {q.data?.notifications.map((n) => (
        <Card key={n.id} title={<>{labels[n.channel] ?? n.channel} <StatusBadge status={n.status} /></>}>
          <p className="small">
            {n.order_id && <Link to={`/owner/orders/${encodeURIComponent(n.order_id)}`}>{n.sub_order_id ?? n.order_id}</Link>}
            {n.payload && <span>{n.payload}</span>}
            <br />
            <span className="muted">
              {pkTime(n.created_at)} · attempts {n.attempts}
              {n.next_attempt_at && n.status === "failed_retry" ? ` · next ${pkTime(n.next_attempt_at)}` : ""}
              {n.last_error ? ` · ${n.last_error}` : ""}
            </span>
          </p>
          {n.status !== "sent" && n.status !== "sending" && (
            <div className="row gap">
              <button type="button" className="btn ghost small" disabled={act.isPending} onClick={() => act.mutate({ id: n.id, action: "retry" })}>
                Retry
              </button>
              <button type="button" className="btn ghost small" disabled={act.isPending} onClick={() => act.mutate({ id: n.id, action: "resolve" })}>
                Mark handled
              </button>
            </div>
          )}
        </Card>
      ))}
    </>
  );
}
