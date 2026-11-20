import { useQuery, useQueryClient } from "@tanstack/react-query";
import { api, refreshCsrf } from "./api";
import type { Me } from "./types";

export function useMe() {
  return useQuery({ queryKey: ["me"], queryFn: () => api<Me>("/auth/me"), staleTime: 60_000 });
}

/** After login/logout/2FA the session identity changes: new CSRF token, fresh "me", drop cached data. */
export function useSessionChanged() {
  const qc = useQueryClient();
  return async (me?: Me) => {
    await refreshCsrf();
    qc.clear();
    if (me) qc.setQueryData(["me"], me);
    else await qc.invalidateQueries({ queryKey: ["me"] });
  };
}
