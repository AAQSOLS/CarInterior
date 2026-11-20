import { useState } from "react";
import { Link, useSearchParams } from "react-router-dom";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { api, pkTime, rs } from "../../api";
import { Card, ErrorBox, StatusBadge } from "../../components";
import type { OwnerOrderRow } from "../../types";

const statuses = ["", "new", "confirmed", "dispatched", "delivered", "cancelled", "returned"];

export function OwnerOrders() {
  const [params, setParams] = useSearchParams();
  const status = params.get("status") ?? "";
  const q = params.get("q") ?? "";
  const from = params.get("from") ?? "";
  const to = params.get("to") ?? "";
  const page = Number(params.get("page") ?? "1");
  const [search, setSearch] = useState(q);

  const qs = new URLSearchParams();
  if (status) qs.set("status", status);
  if (q) qs.set("q", q);
  if (from) qs.set("from", from);
  if (to) qs.set("to", to);

  const query = useQuery({
    queryKey: ["owner", "orders", status, q, from, to, page],
    queryFn: () => api<{ orders: OwnerOrderRow[]; total: number }>(`/owner/orders?${qs.toString()}&page=${page}`),
    placeholderData: keepPreviousData,
    refetchInterval: 60_000,
  });

  function set(key: string, value: string) {
    const next = new URLSearchParams(params);
    if (value) next.set(key, value);
    else next.delete(key);
    next.delete("page");
    setParams(next);
  }

  const total = query.data?.total ?? 0;
  const pages = Math.max(1, Math.ceil(total / 50));

  return (
    <>
      <div className="page-head">
        <h1>Orders</h1>
        <a className="btn ghost small" href={`/api/v1/owner/orders.csv?${qs.toString()}`}>
          ⬇ CSV for courier
        </a>
      </div>
      <form
        className="filters"
        onSubmit={(e) => {
          e.preventDefault();
          set("q", search.trim());
        }}
      >
        <select value={status} onChange={(e) => set("status", e.target.value)} aria-label="Status">
          {statuses.map((s) => (
            <option key={s} value={s}>
              {s || "All statuses"}
            </option>
          ))}
        </select>
        <input type="date" value={from} onChange={(e) => set("from", e.target.value)} aria-label="From" />
        <input type="date" value={to} onChange={(e) => set("to", e.target.value)} aria-label="To" />
        <input type="search" placeholder="Order id, phone or name" value={search} onChange={(e) => setSearch(e.target.value)} />
        <button className="btn">Search</button>
      </form>
      <ErrorBox error={query.error} />
      <p className="muted small">{total} order(s)</p>
      <div className="list">
        {query.data?.orders.map((o) => (
          <Link key={o.order_id} to={`/owner/orders/${encodeURIComponent(o.order_id)}`} className="list-item">
            <Card>
              <div className="row between">
                <strong>{o.order_id}</strong>
                <span>{rs(o.total)}</span>
              </div>
              <div className="muted small">
                {pkTime(o.created_at)} · {o.customer_name} · {o.city}
                {o.utm_source ? ` · ${o.utm_source}` : ""}
              </div>
              <div className="chips">
                {o.sub_orders.map((s) => (
                  <span key={s.id} className="chip">
                    {s.seller_name} <StatusBadge status={s.status} />
                  </span>
                ))}
              </div>
            </Card>
          </Link>
        ))}
      </div>
      {pages > 1 && (
        <div className="row gap center">
          <button className="btn ghost" disabled={page <= 1} onClick={() => setParams(new URLSearchParams({ ...Object.fromEntries(params), page: String(page - 1) }))}>
            ‹ Newer
          </button>
          <span className="muted small">
            Page {page} of {pages}
          </span>
          <button className="btn ghost" disabled={page >= pages} onClick={() => setParams(new URLSearchParams({ ...Object.fromEntries(params), page: String(page + 1) }))}>
            Older ›
          </button>
        </div>
      )}
    </>
  );
}
