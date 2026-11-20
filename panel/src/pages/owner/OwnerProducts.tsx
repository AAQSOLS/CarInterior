import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, rs } from "../../api";
import { Card, ErrorBox } from "../../components";

interface ProductRow {
  sku: string;
  name: string;
  brand: string;
  category: string;
  price: number;
  seller_id: string;
  active: boolean;
}

/** Read-only view of the synced catalog. Prices change in data/products.json, then "Sync catalog". */
export function OwnerProducts() {
  const qc = useQueryClient();
  const q = useQuery({ queryKey: ["owner", "products"], queryFn: () => api<{ products: ProductRow[] }>("/owner/products") });
  const sync = useMutation({
    mutationFn: () => api<{ products: number; deactivated: number }>("/owner/catalog/sync", "POST"),
    onSuccess: () => qc.invalidateQueries({ queryKey: ["owner", "products"] }),
  });
  const products = q.data?.products ?? [];

  return (
    <>
      <div className="page-head">
        <h1>Products</h1>
        <button type="button" className="btn" disabled={sync.isPending} onClick={() => sync.mutate()}>
          {sync.isPending ? "Syncing…" : "Sync catalog"}
        </button>
      </div>
      <p className="muted small">
        Prices and products come from <code>data/products.json</code> (the same file that builds the website). Edit it, deploy the
        website, then press Sync so checkout uses the same prices.
      </p>
      {sync.data && (
        <p className="ok">
          Synced {sync.data.products} product(s){sync.data.deactivated ? `, ${sync.data.deactivated} removed` : ""}.
        </p>
      )}
      <ErrorBox error={q.error ?? sync.error} />
      <Card>
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th>SKU</th>
                <th>Name</th>
                <th>Shop</th>
                <th className="num">Price</th>
                <th>Active</th>
              </tr>
            </thead>
            <tbody>
              {products.map((p) => (
                <tr key={p.sku} className={p.active ? "" : "muted"}>
                  <td>{p.sku}</td>
                  <td>{p.name}</td>
                  <td>{p.seller_id}</td>
                  <td className="num">{rs(p.price)}</td>
                  <td>{p.active ? "yes" : "no"}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Card>
    </>
  );
}
