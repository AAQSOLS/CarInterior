import { useState } from "react";
import { Link } from "react-router-dom";
import { useQuery } from "@tanstack/react-query";
import { api, pkTime, rs } from "../../api";
import { Card, ErrorBox, StatusBadge } from "../../components";
import type { SellerOrderRow } from "../../types";

/** Shop owner's main screen (phone-first): new orders on top. */
export function SellerOrders() {
  const [status, setStatus] = useState("");
  const q = useQuery({
    queryKey: ["seller", "orders", status],
    queryFn: () => api<{ orders: SellerOrderRow[] }>(`/seller/orders${status ? `?status=${status}` : ""}`),
    refetchInterval: 60_000,
  });
  const orders = q.data?.orders ?? [];
  const newCount = orders.filter((o) => o.status === "new").length;

  return (
    <>
      <div className="page-head">
        <h1>My orders</h1>
        <select value={status} onChange={(e) => setStatus(e.target.value)} aria-label="Status">
          <option value="">All</option>
          <option value="new">New</option>
          <option value="confirmed">Confirmed</option>
          <option value="dispatched">Dispatched</option>
          <option value="delivered">Delivered</option>
          <option value="cancelled">Cancelled</option>
          <option value="returned">Returned</option>
        </select>
      </div>
      {newCount > 0 && !status && <p className="alert-banner">{newCount} new order(s): call the customer to confirm.</p>}
      <ErrorBox error={q.error} />
      {!q.isLoading && orders.length === 0 && <p className="muted">No orders yet.</p>}
      <div className="list">
        {orders.map((o) => (
          <Link key={o.id} to={`/seller/orders/${encodeURIComponent(o.id)}`} className="list-item">
            <Card>
              <div className="row between">
                <strong>{o.customer_name}</strong>
                <StatusBadge status={o.status} />
              </div>
              <div className="muted small">
                {o.id} · {pkTime(o.created_at)} · {o.city}
              </div>
              <div className="row between">
                <span className="small">{o.items} item(s)</span>
                <strong>Collect {rs(o.total)}</strong>
              </div>
            </Card>
          </Link>
        ))}
      </div>
    </>
  );
}
