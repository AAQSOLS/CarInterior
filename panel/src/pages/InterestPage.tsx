import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { api } from "../api";
import { Card, ErrorBox } from "../components";
import type { InterestRow } from "../types";

/** Daily anonymous interest per product (approximate). Owner sees all shops; a seller only their own. */
export function InterestPage({ scope }: { scope: "owner" | "seller" }) {
  const [days, setDays] = useState(7);
  const q = useQuery({
    queryKey: [scope, "interest", days],
    queryFn: () => api<{ rows: InterestRow[]; from: string; to: string }>(`/${scope}/interest?days=${days}`),
  });

  const rows = q.data?.rows ?? [];
  const bySku = new Map<string, InterestRow>();
  for (const r of rows) {
    const t = bySku.get(r.sku) ?? { ...r, views: 0, add_to_cart: 0, checkout_started: 0, orders: 0, whatsapp_clicks: 0 };
    t.views += r.views;
    t.add_to_cart += r.add_to_cart;
    t.checkout_started += r.checkout_started;
    t.orders += r.orders;
    t.whatsapp_clicks += r.whatsapp_clicks;
    bySku.set(r.sku, t);
  }
  const totals = [...bySku.values()].sort((a, b) => b.views - a.views);

  return (
    <>
      <div className="page-head">
        <h1>Interest</h1>
        <select value={days} onChange={(e) => setDays(Number(e.target.value))} aria-label="Period">
          <option value={1}>Today</option>
          <option value={7}>7 days</option>
          <option value={30}>30 days</option>
          <option value={90}>90 days</option>
        </select>
      </div>
      <p className="muted small">Approximate: anonymous visitors, each counted once per product per day.</p>
      <ErrorBox error={q.error} />
      <Card>
        {totals.length === 0 && !q.isLoading ? (
          <p className="muted">No activity in this period yet.</p>
        ) : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Product</th>
                  {scope === "owner" && <th>Shop</th>}
                  <th className="num">Views</th>
                  <th className="num">Cart</th>
                  <th className="num">Checkout</th>
                  <th className="num">WhatsApp</th>
                  <th className="num">Orders</th>
                </tr>
              </thead>
              <tbody>
                {totals.map((r) => (
                  <tr key={r.sku}>
                    <td>
                      {r.name}
                      <div className="muted small">{r.sku}</div>
                    </td>
                    {scope === "owner" && <td>{r.seller_id}</td>}
                    <td className="num">{r.views}</td>
                    <td className="num">{r.add_to_cart}</td>
                    <td className="num">{r.checkout_started}</td>
                    <td className="num">{r.whatsapp_clicks}</td>
                    <td className="num">{r.orders}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </>
  );
}
