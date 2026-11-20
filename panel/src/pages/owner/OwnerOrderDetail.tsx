import { useState } from "react";
import { Link, useParams } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, pkTime, rs } from "../../api";
import { Card, ErrorBox, ReasonDialog, StatusBadge } from "../../components";
import type { OwnerOrderDetail } from "../../types";

const allStatuses = ["new", "confirmed", "dispatched", "delivered", "cancelled", "returned"];

export function OwnerOrderDetailPage() {
  const { id = "" } = useParams();
  const qc = useQueryClient();
  const q = useQuery({ queryKey: ["owner", "order", id], queryFn: () => api<OwnerOrderDetail>(`/owner/orders/${encodeURIComponent(id)}`) });
  const [pending, setPending] = useState<{ sub: string; status: string } | null>(null);

  const change = useMutation({
    mutationFn: (v: { sub: string; status: string; reason?: string }) =>
      api(`/owner/sub-orders/${encodeURIComponent(v.sub)}/status`, "POST", { status: v.status, reason: v.reason }),
    onSuccess: () => {
      setPending(null);
      qc.invalidateQueries({ queryKey: ["owner"] });
    },
  });

  const o = q.data?.order;
  if (q.isLoading) return <p className="muted">Loading…</p>;
  if (!o) return <ErrorBox error={q.error ?? new Error("not found")} />;

  function choose(sub: string, status: string) {
    if (status === "cancelled" || status === "returned") setPending({ sub, status });
    else change.mutate({ sub, status });
  }

  return (
    <>
      <p>
        <Link to="/owner/orders">‹ Orders</Link>
      </p>
      <h1>{o.order_id}</h1>
      <Card title="Customer">
        <p>
          <strong>{o.customer_name}</strong> · <a href={`tel:${o.customer_phone}`}>{o.customer_phone}</a>
          {o.customer_email && <> · {o.customer_email}</>}
        </p>
        <p>
          {o.address}, {o.city}
        </p>
        {o.car_model && <p className="muted small">Car: {o.car_model}</p>}
        <p className="muted small">
          {pkTime(o.created_at)} · {o.utm_source || "direct"}
          {o.affiliate ? ` · affiliate ${o.affiliate}` : ""}
        </p>
        <p>
          Goods {rs(o.subtotal)} + delivery {rs(o.delivery_total)} = <strong>{rs(o.total)}</strong> COD
        </p>
      </Card>
      <ErrorBox error={change.error} />
      {o.sub_orders.map((s) => (
        <Card key={s.id} title={<>{s.seller_name ?? s.seller_id} <StatusBadge status={s.status} /></>}>
          <p className="muted small">{s.id}</p>
          <ul className="items">
            {s.items.map((i) => (
              <li key={i.sku}>
                {i.name} × {i.qty} <span className="muted">({rs(i.line_total)})</span>
              </li>
            ))}
          </ul>
          <p>
            Collect <strong>{rs(s.total)}</strong>
            {s.status_reason && <span className="muted"> · {s.status_reason}</span>}
          </p>
          <label className="inline">
            Set status{" "}
            <select value="" onChange={(e) => e.target.value && choose(s.id, e.target.value)} disabled={change.isPending}>
              <option value="">Choose…</option>
              {allStatuses.filter((x) => x !== s.status).map((x) => (
                <option key={x} value={x}>
                  {x}
                </option>
              ))}
            </select>
          </label>
        </Card>
      ))}
      <Card title="History">
        {q.data!.history.length === 0 ? (
          <p className="muted small">No status changes yet.</p>
        ) : (
          <ul className="small">
            {q.data!.history.map((h, i) => (
              <li key={i}>
                {pkTime(h.at)} · {h.sub_order_id.split("-").pop()} · {h.who.split(":")[0]} → {parseStatus(h.afterJson)}
              </li>
            ))}
          </ul>
        )}
      </Card>
      <Card title="Notifications">
        <ul className="small">
          {q.data!.notifications.map((n) => (
            <li key={n.id}>
              {n.channel}: <StatusBadge status={n.status} /> {n.sentVia && `via ${n.sentVia}`} {n.lastError && <span className="muted">({n.lastError})</span>}
            </li>
          ))}
        </ul>
      </Card>
      {pending && (
        <ReasonDialog
          title={`Mark ${pending.status}`}
          busy={change.isPending}
          error={change.error}
          onCancel={() => {
            change.reset();
            setPending(null);
          }}
          onSubmit={(reason) => change.mutate({ ...pending, reason })}
        />
      )}
    </>
  );
}

function parseStatus(json: string | null): string {
  try {
    const v = JSON.parse(json ?? "{}") as { status?: string; reason?: string };
    return (v.status ?? "?") + (v.reason ? ` (${v.reason})` : "");
  } catch {
    return "?";
  }
}
