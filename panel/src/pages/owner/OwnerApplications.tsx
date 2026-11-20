import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, pkTime } from "../../api";
import { Card, ErrorBox, ReasonDialog, StatusBadge } from "../../components";
import type { ApplicationRow } from "../../types";

export function OwnerApplications() {
  const qc = useQueryClient();
  const [status, setStatus] = useState("pending");
  const [rejecting, setRejecting] = useState<ApplicationRow | null>(null);
  const [message, setMessage] = useState("");
  const q = useQuery({
    queryKey: ["owner", "applications", status],
    queryFn: () => api<{ applications: ApplicationRow[] }>(`/owner/applications${status ? `?status=${status}` : ""}`),
  });
  const refresh = () => qc.invalidateQueries({ queryKey: ["owner"] });

  // The button stays disabled while saving; the API is atomic anyway (second click → 409).
  const approve = useMutation({
    mutationFn: (a: ApplicationRow) => api<{ seller_id: string }>(`/owner/applications/${a.id}/approve`, "POST"),
    onSuccess: (r, a) => {
      setMessage(`${a.shop_name} approved as seller ${r.seller_id}. Next: add their contact and invite a user on the Sellers page.`);
      refresh();
    },
  });
  const reject = useMutation({
    mutationFn: (v: { a: ApplicationRow; reason: string }) => api(`/owner/applications/${v.a.id}/reject`, "POST", { reason: v.reason }),
    onSuccess: () => {
      setRejecting(null);
      refresh();
    },
  });

  return (
    <>
      <div className="page-head">
        <h1>Applications</h1>
        <select value={status} onChange={(e) => setStatus(e.target.value)} aria-label="Status">
          <option value="pending">Pending</option>
          <option value="approved">Approved</option>
          <option value="rejected">Rejected</option>
          <option value="">All</option>
        </select>
      </div>
      {message && <p className="ok">{message}</p>}
      <ErrorBox error={q.error ?? approve.error ?? reject.error} />
      {q.data?.applications.length === 0 && <p className="muted">Nothing here.</p>}
      {q.data?.applications.map((a) => (
        <Card key={a.id} title={<>{a.shop_name} <StatusBadge status={a.status} /></>}>
          <p className="small">
            {a.application_id} · {pkTime(a.created_at)}
            <br />
            {a.contact_person} · <a href={`tel:${a.phone}`}>{a.phone}</a> · {a.city}, {a.area}
            <br />
            Categories: {a.categories}
            {a.social_link && (
              <>
                <br />
                <a href={a.social_link} target="_blank" rel="noopener noreferrer">
                  {a.social_link}
                </a>
              </>
            )}
          </p>
          {a.status === "pending" && (
            <div className="row gap">
              <button type="button" className="btn primary" disabled={approve.isPending} onClick={() => approve.mutate(a)}>
                {approve.isPending && approve.variables?.id === a.id ? "Approving…" : "Approve"}
              </button>
              <button type="button" className="btn ghost" disabled={approve.isPending} onClick={() => setRejecting(a)}>
                Reject
              </button>
            </div>
          )}
        </Card>
      ))}
      {rejecting && (
        <ReasonDialog
          title={`Reject ${rejecting.shop_name}`}
          busy={reject.isPending}
          error={reject.error}
          onCancel={() => {
            reject.reset();
            setRejecting(null);
          }}
          onSubmit={(reason) => reject.mutate({ a: rejecting, reason })}
        />
      )}
    </>
  );
}
