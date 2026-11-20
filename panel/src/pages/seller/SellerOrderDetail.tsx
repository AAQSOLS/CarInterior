import { useState } from "react";
import { Link, useParams } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, pkTime, rs } from "../../api";
import { Card, ErrorBox, ReasonDialog, StatusBadge } from "../../components";
import type { SellerOrderDetail } from "../../types";

const actionLabel: Record<string, string> = {
  confirmed: "✓ Confirmed with customer",
  dispatched: "🚚 Dispatched",
  delivered: "✓ Delivered + cash collected",
  cancelled: "Cancel order",
  returned: "Returned",
};

export function SellerOrderDetailPage() {
  const { id = "" } = useParams();
  const qc = useQueryClient();
  const q = useQuery({ queryKey: ["seller", "order", id], queryFn: () => api<SellerOrderDetail>(`/seller/orders/${encodeURIComponent(id)}`) });
  const [needReason, setNeedReason] = useState<string | null>(null);
  const change = useMutation({
    mutationFn: (v: { status: string; reason?: string }) => api(`/seller/orders/${encodeURIComponent(id)}/status`, "POST", v),
    onSuccess: () => {
      setNeedReason(null);
      qc.invalidateQueries({ queryKey: ["seller"] });
    },
  });

  if (q.isLoading) return <p className="muted">Loading…</p>;
  const o = q.data?.order;
  if (!o) return <ErrorBox error={q.error ?? new Error("not found")} />;

  const whatsapp = "https://wa.me/92" + o.customer_phone.replace(/^0/, "");

  return (
    <>
      <p>
        <Link to="/seller">‹ My orders</Link>
      </p>
      <div className="page-head">
        <h1>{o.customer_name}</h1>
        <StatusBadge status={o.status} />
      </div>
      <Card title="Customer">
        <p className="row gap">
          <a className="btn" href={`tel:${o.customer_phone}`}>
            📞 Call {o.customer_phone}
          </a>
          <a className="btn ghost" href={whatsapp} target="_blank" rel="noopener noreferrer">
            WhatsApp
          </a>
        </p>
        <p>
          {o.address}, {o.city}
        </p>
        {o.car_model && <p className="muted small">Car: {o.car_model}</p>}
        <p className="muted small">
          {o.id} · {pkTime(o.created_at)}
        </p>
      </Card>
      <Card title="Items">
        <ul className="items">
          {o.items.map((i) => (
            <li key={i.sku}>
              {i.name} × {i.qty} <span className="muted">({rs(i.line_total)})</span>
            </li>
          ))}
        </ul>
        <p>
          Goods {rs(o.subtotal)} + delivery {rs(o.shipping)} = <strong>collect {rs(o.total)}</strong>
        </p>
        {o.status_reason && <p className="muted small">Reason: {o.status_reason}</p>}
      </Card>
      <ErrorBox error={change.error} />
      {o.next_statuses.length > 0 && (
        <div className="actions">
          {o.next_statuses.map((s) => (
            <button
              key={s}
              type="button"
              className={"btn block " + (s === "cancelled" || s === "returned" ? "ghost danger" : "primary")}
              disabled={change.isPending}
              onClick={() => (s === "cancelled" || s === "returned" ? setNeedReason(s) : change.mutate({ status: s }))}
            >
              {actionLabel[s] ?? s}
            </button>
          ))}
        </div>
      )}
      {needReason && (
        <ReasonDialog
          title={needReason === "cancelled" ? "Why is it cancelled?" : "Why was it returned?"}
          busy={change.isPending}
          error={change.error}
          onCancel={() => {
            change.reset();
            setNeedReason(null);
          }}
          onSubmit={(reason) => change.mutate({ status: needReason, reason })}
        />
      )}
    </>
  );
}
