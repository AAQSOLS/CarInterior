import { useState, type FormEvent, type ReactNode } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, pkTime, rs } from "../../api";
import { Card, ErrorBox, ReasonDialog } from "../../components";
import type { StockItem, StockItemDetail, StockList, StockMovement, StockPurchase } from "../../types";

/**
 * Stock counting. One shared count for the shop and the online orders, entered by the owner only.
 * Purchase rates and supplier names are shown here and nowhere else (the API serves them only to the owner).
 * The customer rate list (/rates, no login) shows the name and the SELLING price of the items ticked here.
 */

/** The customer page on this server. It is served by the API itself, outside the panel. */
const RATE_LIST_PATH = "/rates";

type Dialog =
  | { kind: "purchase" }
  | { kind: "newItem" }
  | { kind: "item"; id: number }
  | { kind: "sale"; item: StockItem }
  | { kind: "count"; item: StockItem }
  | { kind: "edit"; item: StockItem }
  | { kind: "undo"; itemId: number; movementId: number };

const STOCK = ["owner", "stock"] as const;

const qtyText = (n: number, unit: string) => `${n.toLocaleString("en-PK")} ${unit}${Math.abs(n) === 1 ? "" : "s"}`;
const pkDay = (day: string) =>
  new Date(day + "T12:00:00+05:00").toLocaleDateString("en-GB", { timeZone: "Asia/Karachi", day: "2-digit", month: "short", year: "numeric" });
const todayPk = () => new Date().toLocaleDateString("en-CA", { timeZone: "Asia/Karachi" }); // YYYY-MM-DD
/** Whole number from a text box, or NaN. */
const int = (s: string) => (/^\d{1,9}$/.test(s.trim()) ? parseInt(s.trim(), 10) : NaN);

export function OwnerStock() {
  const qc = useQueryClient();
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [showHidden, setShowHidden] = useState(false);
  const list = useQuery({ queryKey: STOCK, queryFn: () => api<StockList>("/owner/stock") });
  const refresh = () => qc.invalidateQueries({ queryKey: STOCK });

  const items = list.data?.items ?? [];
  const visible = items.filter((i) => showHidden || i.active);
  const hiddenCount = items.filter((i) => !i.active).length;
  const belowZero = items.filter((i) => i.on_hand < 0).length;
  const onRateList = items.filter((i) => i.active && i.on_rate_list && i.sale_price != null).length;
  const backToItem = (id: number) => {
    refresh();
    setDialog({ kind: "item", id });
  };

  return (
    <>
      <div className="page-head">
        <h1>Stock</h1>
        <div className="row gap">
          <button type="button" className="btn primary" onClick={() => setDialog({ kind: "purchase" })}>
            Add purchase
          </button>
          <button type="button" className="btn" onClick={() => setDialog({ kind: "newItem" })}>
            New item
          </button>
        </div>
      </div>
      <p className="muted small">
        One count for the shop and the online orders. Only the owner sees this page. Purchase rates and supplier names are never shown on
        the website.
      </p>
      <ErrorBox error={list.error} />
      {list.data && <RateListBar count={onRateList} publicUrl={list.data.rate_list_url ?? null} />}

      <div className="stats">
        <div className="stat">
          <span className="stat-value">{list.data ? rs(list.data.total_value) : "–"}</span>
          <span className="stat-label">Stock value (at purchase rates)</span>
        </div>
        <div className="stat">
          <span className="stat-value">{list.data ? items.filter((i) => i.active).length : "–"}</span>
          <span className="stat-label">Items</span>
        </div>
        {belowZero > 0 && (
          <div className="stat">
            <span className="stat-value neg">{belowZero}</span>
            <span className="stat-label">Below zero: a purchase is not entered yet</span>
          </div>
        )}
      </div>

      <Card>
        {list.data && visible.length === 0 ? (
          <p className="muted">No stock yet. Press “Add purchase” and enter your first invoice.</p>
        ) : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Item</th>
                  <th className="num">In stock</th>
                  <th className="num hide-sm">Last rate</th>
                  <th className="num hide-sm">Value</th>
                  <th className="num">Selling price</th>
                </tr>
              </thead>
              <tbody>
                {visible.map((i) => (
                  <tr key={i.id} className={i.active ? "" : "muted"}>
                    <td>
                      <button type="button" className="link stock-link" onClick={() => setDialog({ kind: "item", id: i.id })}>
                        {i.name}
                      </button>
                      <div className="muted small">
                        {i.code}
                        {i.active ? "" : " · hidden"}
                      </div>
                    </td>
                    <td className={"num" + (i.on_hand < 0 ? " neg" : "")}>{qtyText(i.on_hand, i.unit)}</td>
                    <td className="num hide-sm">{i.last_rate == null ? "–" : rs(i.last_rate)}</td>
                    <td className="num hide-sm">{rs(i.value)}</td>
                    <td className="num">
                      {i.sale_price == null ? "–" : rs(i.sale_price)}
                      {i.on_rate_list && i.sale_price != null && <div className="muted small">on rate list</div>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {hiddenCount > 0 && (
          <button type="button" className="btn ghost small" onClick={() => setShowHidden(!showHidden)}>
            {showHidden ? "Hide" : "Show"} {hiddenCount} hidden item(s)
          </button>
        )}
      </Card>

      <Purchases />

      {dialog?.kind === "purchase" && (
        <PurchaseForm
          items={items}
          units={list.data?.units ?? ["pair", "piece"]}
          onCancel={() => setDialog(null)}
          onDone={() => {
            refresh();
            setDialog(null);
          }}
        />
      )}
      {dialog?.kind === "newItem" && (
        <ItemForm
          units={list.data?.units ?? ["pair", "piece"]}
          onCancel={() => setDialog(null)}
          onDone={() => {
            refresh();
            setDialog(null);
          }}
        />
      )}
      {dialog?.kind === "item" && <ItemSheet id={dialog.id} open={setDialog} onClose={() => setDialog(null)} />}
      {dialog?.kind === "sale" && (
        <SaleForm item={dialog.item} channels={list.data?.channels ?? ["shop", "online"]} onCancel={() => setDialog({ kind: "item", id: dialog.item.id })} onDone={() => backToItem(dialog.item.id)} />
      )}
      {dialog?.kind === "count" && (
        <CountForm item={dialog.item} onCancel={() => setDialog({ kind: "item", id: dialog.item.id })} onDone={() => backToItem(dialog.item.id)} />
      )}
      {dialog?.kind === "edit" && (
        <ItemForm
          item={dialog.item}
          units={list.data?.units ?? ["pair", "piece"]}
          onCancel={() => setDialog({ kind: "item", id: dialog.item.id })}
          onDone={() => backToItem(dialog.item.id)}
        />
      )}
      {dialog?.kind === "undo" && <UndoDialog movementId={dialog.movementId} onCancel={() => setDialog({ kind: "item", id: dialog.itemId })} onDone={() => backToItem(dialog.itemId)} />}
    </>
  );
}

/** Link to the page customers open without a login, with a button that copies its address. */
function RateListBar({ count, publicUrl }: { count: number; publicUrl: string | null }) {
  const [copied, setCopied] = useState(false);
  // The customers' own address when the server has one (rates.example.com), else this server's /rates.
  const url = publicUrl || window.location.origin + RATE_LIST_PATH;
  async function copy() {
    try {
      await navigator.clipboard.writeText(url);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2500);
    } catch {
      window.prompt("Copy this address", url);
    }
  }
  return (
    <div className="rate-list-bar">
      <div>
        <strong>Customer rate list</strong>
        <div className="muted small">
          {count === 0
            ? "No item is on it yet. Open an item, press Edit, enter a selling price and tick the box."
            : `${count} item${count === 1 ? "" : "s"} on it. Customers open it without a login and see the name and the selling price only.`}
        </div>
        <div className="muted small rate-list-url">{url}</div>
      </div>
      <div className="row gap">
        <a className="btn small" href={url} target="_blank" rel="noopener">
          Open
        </a>
        <button type="button" className="btn small" onClick={copy}>
          {copied ? "Copied" : "Copy link"}
        </button>
      </div>
    </div>
  );
}

function Sheet({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className="dialog-backdrop" role="dialog" aria-modal="true" aria-label={title}>
      <div className="dialog tall">
        <h3>{title}</h3>
        {children}
      </div>
    </div>
  );
}

// ---------------------------------------------------------------- one item: numbers, actions, history

function ItemSheet({ id, open, onClose }: { id: number; open: (d: Dialog) => void; onClose: () => void }) {
  const q = useQuery({ queryKey: [...STOCK, "item", id], queryFn: () => api<StockItemDetail>(`/owner/stock/items/${id}`) });
  const item = q.data?.item;
  return (
    <Sheet title={item ? item.name : "Stock item"}>
      <ErrorBox error={q.error} />
      {item && (
        <>
          <p className="muted small">
            {item.code} · counted by the {item.unit}
            {item.active ? "" : " · hidden"}
            {item.note ? ` · ${item.note}` : ""}
          </p>
          <div className="stats">
            <div className="stat">
              <span className={"stat-value" + (item.on_hand < 0 ? " neg" : "")}>{qtyText(item.on_hand, item.unit)}</span>
              <span className="stat-label">In stock</span>
            </div>
            <div className="stat">
              <span className="stat-value">{item.last_rate == null ? "–" : rs(item.last_rate)}</span>
              <span className="stat-label">Last purchase rate</span>
            </div>
            <div className="stat">
              <span className="stat-value">{rs(item.value)}</span>
              <span className="stat-label">Value · average rate {rs(item.avg_rate)}</span>
            </div>
            <div className="stat">
              <span className="stat-value">{item.sale_price == null ? "–" : rs(item.sale_price)}</span>
              <span className="stat-label">
                Selling price · {item.on_rate_list && item.sale_price != null ? "on the customer rate list" : "not on the rate list"}
              </span>
            </div>
          </div>
          {item.on_hand < 0 && <p className="error small">The count is below zero. A purchase for this item is not entered yet.</p>}
          <div className="row gap">
            <button type="button" className="btn primary" onClick={() => open({ kind: "sale", item })}>
              Record a sale
            </button>
            <button type="button" className="btn" onClick={() => open({ kind: "count", item })}>
              Correct the count
            </button>
            <button type="button" className="btn ghost" onClick={() => open({ kind: "edit", item })}>
              Edit
            </button>
          </div>

          <h3>History</h3>
          {q.data!.movements.length === 0 && <p className="muted small">Nothing yet.</p>}
          <ul className="stock-history">
            {q.data!.movements.map((m) => (
              <li key={m.id} className={m.reversed ? "undone" : ""}>
                <div>
                  <span className={m.qty < 0 ? "neg" : "ok"}>
                    {m.qty > 0 ? "+" : "−"}
                    {qtyText(Math.abs(m.qty), item.unit)}
                  </span>{" "}
                  · {movementText(m)}
                  <div className="muted small">
                    {pkTime(m.at)}
                    {m.note ? ` · ${m.note}` : ""}
                    {m.reversed ? " · undone" : ""}
                  </div>
                </div>
                {!m.reversed && m.reverses_id == null && (
                  <button type="button" className="btn ghost small" onClick={() => open({ kind: "undo", itemId: id, movementId: m.id })}>
                    Undo
                  </button>
                )}
              </li>
            ))}
          </ul>
        </>
      )}
      <button type="button" className="btn block" onClick={onClose}>
        Close
      </button>
    </Sheet>
  );
}

function movementText(m: StockMovement): string {
  if (m.reverses_id != null) return "undo of a wrong entry";
  if (m.kind === "purchase") {
    return `bought at ${rs(m.unit_cost)} each` + (m.supplier ? ` · ${m.supplier}` : "") + (m.invoice_date ? ` · invoice of ${pkDay(m.invoice_date)}` : "");
  }
  if (m.kind === "sale") {
    return `sold ${m.channel === "online" ? "online" : "in the shop"}` + (m.unit_price != null ? ` for ${rs(m.unit_price)} each` : "");
  }
  return "count corrected";
}

function UndoDialog({ movementId, onDone, onCancel }: { movementId: number; onDone: () => void; onCancel: () => void }) {
  const undo = useMutation({
    mutationFn: (reason: string) => api(`/owner/stock/movements/${movementId}/undo`, "POST", { reason }),
    onSuccess: onDone,
  });
  return <ReasonDialog title="Undo this entry? It stays in the history, marked as undone." busy={undo.isPending} error={undo.error} onSubmit={(r) => undo.mutate(r)} onCancel={onCancel} />;
}

// ---------------------------------------------------------------- forms

function SaleForm({ item, channels, onDone, onCancel }: { item: StockItem; channels: string[]; onDone: () => void; onCancel: () => void }) {
  const [qty, setQty] = useState("1");
  const [channel, setChannel] = useState(channels[0] ?? "shop");
  const [price, setPrice] = useState(item.sale_price == null ? "" : String(item.sale_price)); // starts at the selling price
  const [note, setNote] = useState("");
  const n = int(qty);
  const valid = n >= 1 && (price.trim() === "" || !Number.isNaN(int(price)));
  const save = useMutation({
    mutationFn: () => api("/owner/stock/sales", "POST", { item_id: item.id, qty: n, channel, price: price.trim() === "" ? null : int(price), note }),
    onSuccess: onDone,
  });
  function submit(e: FormEvent) {
    e.preventDefault();
    if (valid) save.mutate();
  }
  return (
    <Sheet title={`Sale: ${item.name}`}>
      <form onSubmit={submit}>
        <p className="muted small">
          In stock now: {qtyText(item.on_hand, item.unit)}
        </p>
        <label>
          How many ({item.unit}s)
          <input inputMode="numeric" value={qty} onChange={(e) => setQty(e.target.value)} required autoFocus />
        </label>
        <label>
          Where
          <select value={channel} onChange={(e) => setChannel(e.target.value)}>
            {channels.map((c) => (
              <option key={c} value={c}>
                {c === "online" ? "Online order" : "Shop counter"}
              </option>
            ))}
          </select>
        </label>
        <label>
          Sold for, each (Rs). You can leave this empty.
          <input inputMode="numeric" value={price} onChange={(e) => setPrice(e.target.value)} />
        </label>
        <label>
          Note (optional)
          <input value={note} onChange={(e) => setNote(e.target.value)} maxLength={200} />
        </label>
        {n > item.on_hand && <p className="muted small">This is more than the count. The count will go below zero until you enter the purchase.</p>}
        <ErrorBox error={save.error} />
        <div className="row gap">
          <button className="btn primary" disabled={!valid || save.isPending}>
            {save.isPending ? "Saving…" : "Save sale"}
          </button>
          <button type="button" className="btn ghost" onClick={onCancel} disabled={save.isPending}>
            Back
          </button>
        </div>
      </form>
    </Sheet>
  );
}

function CountForm({ item, onDone, onCancel }: { item: StockItem; onDone: () => void; onCancel: () => void }) {
  const [counted, setCounted] = useState("");
  const [reason, setReason] = useState("");
  const n = int(counted);
  const valid = !Number.isNaN(n) && reason.trim() !== "";
  const save = useMutation({
    mutationFn: () => api("/owner/stock/corrections", "POST", { item_id: item.id, counted: n, reason: reason.trim() }),
    onSuccess: onDone,
  });
  function submit(e: FormEvent) {
    e.preventDefault();
    if (valid) save.mutate();
  }
  return (
    <Sheet title={`Count: ${item.name}`}>
      <form onSubmit={submit}>
        <p className="muted small">The count here says {qtyText(item.on_hand, item.unit)}. Count the shelf and type what is really there.</p>
        <label>
          Counted now ({item.unit}s)
          <input inputMode="numeric" value={counted} onChange={(e) => setCounted(e.target.value)} required autoFocus />
        </label>
        <label>
          Reason
          <input value={reason} onChange={(e) => setReason(e.target.value)} maxLength={200} placeholder="weekly count, one broken, …" required />
        </label>
        {!Number.isNaN(n) && n !== item.on_hand && (
          <p className="small">
            The count will change by {n - item.on_hand > 0 ? "+" : "−"}
            {Math.abs(n - item.on_hand)}.
          </p>
        )}
        <ErrorBox error={save.error} />
        <div className="row gap">
          <button className="btn primary" disabled={!valid || save.isPending}>
            {save.isPending ? "Saving…" : "Save count"}
          </button>
          <button type="button" className="btn ghost" onClick={onCancel} disabled={save.isPending}>
            Back
          </button>
        </div>
      </form>
    </Sheet>
  );
}

function ItemForm({ item, units, onDone, onCancel }: { item?: StockItem; units: string[]; onDone: () => void; onCancel: () => void }) {
  const [form, setForm] = useState({ code: item?.code ?? "", name: item?.name ?? "", unit: item?.unit ?? "pair", note: item?.note ?? "", active: item?.active ?? true });
  const [salePrice, setSalePrice] = useState(item?.sale_price == null ? "" : String(item.sale_price));
  const [onRateList, setOnRateList] = useState(item?.on_rate_list ?? false);
  const price = salePrice.trim() === "" ? 0 : int(salePrice); // 0 = no selling price
  const priceBad = Number.isNaN(price);
  const needsPrice = onRateList && price === 0;
  const save = useMutation({
    mutationFn: () => {
      const body = { ...form, sale_price: price, on_rate_list: onRateList };
      return item ? api(`/owner/stock/items/${item.id}`, "PUT", body) : api("/owner/stock/items", "POST", body);
    },
    onSuccess: onDone,
  });
  function submit(e: FormEvent) {
    e.preventDefault();
    if (!priceBad && !needsPrice) save.mutate();
  }
  return (
    <Sheet title={item ? "Edit item" : "New item"}>
      <form onSubmit={submit}>
        <label>
          Code (as printed on the box)
          <input value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} maxLength={40} required autoFocus={!item} />
        </label>
        <label>
          Name
          <input value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} maxLength={120} required />
        </label>
        <label>
          Counted by the
          <select value={form.unit} onChange={(e) => setForm({ ...form, unit: e.target.value })}>
            {units.map((u) => (
              <option key={u} value={u}>
                {u === "pair" ? "pair (one box of 2)" : u}
              </option>
            ))}
          </select>
        </label>
        <label>
          Note (optional, only you see it)
          <input value={form.note} onChange={(e) => setForm({ ...form, note: e.target.value })} maxLength={200} />
        </label>
        <label>
          Selling price for 1 {form.unit} (Rs). You can leave this empty.
          <input inputMode="numeric" value={salePrice} onChange={(e) => setSalePrice(e.target.value)} />
        </label>
        {priceBad && <p className="error small">Enter the price as a whole number, like 14500.</p>}
        <label className="check">
          <input type="checkbox" checked={onRateList} onChange={(e) => setOnRateList(e.target.checked)} />
          Show on the customer rate list
        </label>
        {onRateList && (
          <p className="muted small">
            Customers will see the name exactly as you wrote it above, and the selling price. They never see the purchase rate, the note
            or the count.
          </p>
        )}
        {needsPrice && <p className="error small">Enter a selling price first.</p>}
        {item && (
          <label className="check">
            <input type="checkbox" checked={form.active} onChange={(e) => setForm({ ...form, active: e.target.checked })} />
            Show this item in the list
          </label>
        )}
        <ErrorBox error={save.error} />
        <div className="row gap">
          <button className="btn primary" disabled={save.isPending || priceBad || needsPrice}>
            {save.isPending ? "Saving…" : "Save"}
          </button>
          <button type="button" className="btn ghost" onClick={onCancel} disabled={save.isPending}>
            Back
          </button>
        </div>
      </form>
    </Sheet>
  );
}

interface PurchaseLine {
  key: number;
  item: string; // "" = not chosen, "new" = new item, otherwise the item id
  code: string;
  name: string;
  unit: string;
  qty: string;
  rate: string;
}

function PurchaseForm({ items, units, onDone, onCancel }: { items: StockItem[]; units: string[]; onDone: () => void; onCancel: () => void }) {
  const blank = (key: number): PurchaseLine => ({ key, item: items.length === 0 ? "new" : "", code: "", name: "", unit: "pair", qty: "1", rate: "" });
  const [head, setHead] = useState({ supplier: "", invoice_date: todayPk(), paid: true, note: "" });
  const [lines, setLines] = useState<PurchaseLine[]>([blank(1)]);
  const [nextKey, setNextKey] = useState(2);
  const set = (key: number, patch: Partial<PurchaseLine>) => setLines(lines.map((l) => (l.key === key ? { ...l, ...patch } : l)));

  const lineOk = (l: PurchaseLine) =>
    int(l.qty) >= 1 && !Number.isNaN(int(l.rate)) && (l.item === "new" ? l.code.trim() !== "" && l.name.trim() !== "" : l.item !== "");
  const valid = lines.length > 0 && lines.every(lineOk);
  const total = lines.reduce((sum, l) => sum + (lineOk(l) ? int(l.qty) * int(l.rate) : 0), 0);

  const save = useMutation({
    mutationFn: () =>
      api("/owner/stock/purchases", "POST", {
        ...head,
        lines: lines.map((l) => ({
          ...(l.item === "new" ? { new_item: { code: l.code.trim(), name: l.name.trim(), unit: l.unit } } : { item_id: Number(l.item) }),
          qty: int(l.qty),
          rate: int(l.rate),
        })),
      }),
    onSuccess: onDone,
  });
  function submit(e: FormEvent) {
    e.preventDefault();
    if (valid) save.mutate();
  }

  return (
    <Sheet title="Add purchase">
      <form onSubmit={submit}>
        <label>
          Supplier
          <input value={head.supplier} onChange={(e) => setHead({ ...head, supplier: e.target.value })} maxLength={120} autoFocus />
        </label>
        <label>
          Invoice date
          <input type="date" value={head.invoice_date} max={todayPk()} onChange={(e) => setHead({ ...head, invoice_date: e.target.value })} required />
        </label>

        {lines.map((l, index) => (
          <fieldset key={l.key} className="stock-line">
            <legend>Line {index + 1}</legend>
            <label>
              Item
              <select value={l.item} onChange={(e) => set(l.key, { item: e.target.value })} required>
                <option value="">Choose…</option>
                {items.map((i) => (
                  <option key={i.id} value={String(i.id)}>
                    {i.code} · {i.name}
                  </option>
                ))}
                <option value="new">＋ New item</option>
              </select>
            </label>
            {l.item === "new" && (
              <>
                <label>
                  Code (as printed on the box)
                  <input value={l.code} onChange={(e) => set(l.key, { code: e.target.value })} maxLength={40} required />
                </label>
                <label>
                  Name
                  <input value={l.name} onChange={(e) => set(l.key, { name: e.target.value })} maxLength={120} required />
                </label>
                <label>
                  Counted by the
                  <select value={l.unit} onChange={(e) => set(l.key, { unit: e.target.value })}>
                    {units.map((u) => (
                      <option key={u} value={u}>
                        {u === "pair" ? "pair (one box of 2)" : u}
                      </option>
                    ))}
                  </select>
                </label>
              </>
            )}
            <div className="stock-line-nums">
              <label>
                Quantity
                <input inputMode="numeric" value={l.qty} onChange={(e) => set(l.key, { qty: e.target.value })} required />
              </label>
              <label>
                Rate, each (Rs)
                <input inputMode="numeric" value={l.rate} onChange={(e) => set(l.key, { rate: e.target.value })} required />
              </label>
            </div>
            <div className="row between small">
              <span className="muted">{lineOk(l) ? `Line total ${rs(int(l.qty) * int(l.rate))}` : " "}</span>
              {lines.length > 1 && (
                <button type="button" className="btn ghost small danger" onClick={() => setLines(lines.filter((x) => x.key !== l.key))}>
                  Remove line
                </button>
              )}
            </div>
          </fieldset>
        ))}
        <button
          type="button"
          className="btn small"
          onClick={() => {
            setLines([...lines, blank(nextKey)]);
            setNextKey(nextKey + 1);
          }}
        >
          Add another line
        </button>

        <label className="check">
          <input type="checkbox" checked={head.paid} onChange={(e) => setHead({ ...head, paid: e.target.checked })} />
          This invoice is paid
        </label>
        <label>
          Note (optional)
          <input value={head.note} onChange={(e) => setHead({ ...head, note: e.target.value })} maxLength={200} />
        </label>
        <p>
          <strong>Invoice total {rs(total)}</strong>
        </p>
        <ErrorBox error={save.error} />
        <div className="row gap">
          <button className="btn primary" disabled={!valid || save.isPending}>
            {save.isPending ? "Saving…" : "Save purchase"}
          </button>
          <button type="button" className="btn ghost" onClick={onCancel} disabled={save.isPending}>
            Cancel
          </button>
        </div>
      </form>
    </Sheet>
  );
}

// ---------------------------------------------------------------- invoices

function Purchases() {
  const qc = useQueryClient();
  const q = useQuery({ queryKey: [...STOCK, "purchases"], queryFn: () => api<{ purchases: StockPurchase[] }>("/owner/stock/purchases") });
  const setPaid = useMutation({
    mutationFn: (v: { id: number; paid: boolean }) => api(`/owner/stock/purchases/${v.id}`, "PUT", { paid: v.paid }),
    onSuccess: () => qc.invalidateQueries({ queryKey: STOCK }),
  });
  const purchases = q.data?.purchases ?? [];
  if (!q.error && purchases.length === 0) return null;
  return (
    <Card title="Purchases">
      <ErrorBox error={q.error ?? setPaid.error} />
      {purchases.map((p) => (
        <details key={p.id} className="stock-purchase">
          <summary>
            <span>
              {pkDay(p.invoice_date)} · {p.supplier || "no supplier name"} · <strong>{rs(p.total)}</strong>
            </span>
            <span className={"badge " + (p.paid ? "badge-delivered" : "badge-cancelled")}>{p.paid ? "paid" : "not paid"}</span>
          </summary>
          <ul className="items small">
            {p.lines.map((l) => (
              <li key={l.movement_id} className={l.reversed ? "undone" : ""}>
                {l.code} · {l.name}: {qtyText(l.qty, l.unit)} at {rs(l.rate)}
                {l.reversed ? " (undone)" : ""}
              </li>
            ))}
          </ul>
          {p.note && <p className="muted small">{p.note}</p>}
          <button type="button" className="btn ghost small" disabled={setPaid.isPending} onClick={() => setPaid.mutate({ id: p.id, paid: !p.paid })}>
            Mark as {p.paid ? "not paid" : "paid"}
          </button>
        </details>
      ))}
    </Card>
  );
}
