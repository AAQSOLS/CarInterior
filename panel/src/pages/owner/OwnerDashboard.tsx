import { Link } from "react-router-dom";
import { useQuery } from "@tanstack/react-query";
import { api, pkTime, rs } from "../../api";
import { Card, ErrorBox } from "../../components";

interface Dashboard {
  today: string;
  orders_today: number;
  revenue_today: number;
  sub_orders_by_status: Array<{ status: string; count: number }>;
  notifications_open: Array<{ status: string; count: number }>;
  pending_applications: number;
  interest_today: { views: number; add_to_cart: number; orders: number };
  worker: { last_run_at: string | null; last_error: string };
}

export function OwnerDashboard() {
  const q = useQuery({ queryKey: ["owner", "dashboard"], queryFn: () => api<Dashboard>("/owner/dashboard"), refetchInterval: 30_000 });
  const d = q.data;
  const count = (list: Array<{ status: string; count: number }> | undefined, s: string) => list?.find((x) => x.status === s)?.count ?? 0;
  const problems = count(d?.notifications_open, "needs_manual") + count(d?.notifications_open, "gave_up");
  const workerAgeMin = d?.worker.last_run_at ? (Date.now() - new Date(d.worker.last_run_at).getTime()) / 60000 : null;

  return (
    <>
      <h1>Dashboard</h1>
      <ErrorBox error={q.error} />
      {problems > 0 && (
        <Link to="/owner/notifications" className="alert-banner">
          ⚠ {problems} notification(s) were not delivered. Call the shop / customer, then mark them handled.
        </Link>
      )}
      {d && (workerAgeMin === null || workerAgeMin > 5) && (
        <p className="alert-banner">⚠ Notification worker has not run {workerAgeMin === null ? "since start-up" : `for ${Math.round(workerAgeMin)} min`}.</p>
      )}
      <div className="stats">
        <Stat label="Orders today" value={d?.orders_today ?? "–"} />
        <Stat label="Value today" value={d ? rs(d.revenue_today) : "–"} />
        <Stat label="New (to confirm)" value={count(d?.sub_orders_by_status, "new")} to="/owner/orders?status=new" />
        <Stat label="Confirmed" value={count(d?.sub_orders_by_status, "confirmed")} to="/owner/orders?status=confirmed" />
        <Stat label="Dispatched" value={count(d?.sub_orders_by_status, "dispatched")} to="/owner/orders?status=dispatched" />
        <Stat label="Applications" value={d?.pending_applications ?? "–"} to="/owner/applications" />
      </div>
      <Card title="Today's interest (approximate)">
        <p>
          {d?.interest_today.views ?? 0} product views · {d?.interest_today.add_to_cart ?? 0} added to cart · {d?.interest_today.orders ?? 0} ordered
        </p>
      </Card>
      <Card title="Notifications">
        <p className="small">
          Pending {count(d?.notifications_open, "pending")} · Retrying {count(d?.notifications_open, "failed_retry")} · Needs action{" "}
          {count(d?.notifications_open, "needs_manual")} · Gave up {count(d?.notifications_open, "gave_up")}
        </p>
        <p className="muted small">Worker last run: {d?.worker.last_run_at ? pkTime(d.worker.last_run_at) : "not yet"}</p>
      </Card>
    </>
  );
}

function Stat({ label, value, to }: { label: string; value: string | number; to?: string }) {
  const body = (
    <>
      <span className="stat-value">{value}</span>
      <span className="stat-label">{label}</span>
    </>
  );
  return to ? (
    <Link className="stat" to={to}>
      {body}
    </Link>
  ) : (
    <div className="stat">{body}</div>
  );
}
