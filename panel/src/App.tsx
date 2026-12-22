import { Navigate, Route, Routes, useLocation } from "react-router-dom";
import { useMe } from "./auth";
import { Layout } from "./components";
import { LoginPage } from "./pages/LoginPage";
import { InvitePage } from "./pages/InvitePage";
import { TwoFactorSetupPage } from "./pages/TwoFactorSetupPage";
import { AccountPage } from "./pages/AccountPage";
import { OwnerDashboard } from "./pages/owner/OwnerDashboard";
import { OwnerOrders } from "./pages/owner/OwnerOrders";
import { OwnerOrderDetailPage } from "./pages/owner/OwnerOrderDetail";
import { OwnerSellers } from "./pages/owner/OwnerSellers";
import { OwnerApplications } from "./pages/owner/OwnerApplications";
import { OwnerProducts } from "./pages/owner/OwnerProducts";
import { OwnerStock } from "./pages/owner/OwnerStock";
import { OwnerNotifications } from "./pages/owner/OwnerNotifications";
import { InterestPage } from "./pages/InterestPage";
import { SellerOrders } from "./pages/seller/SellerOrders";
import { SellerOrderDetailPage } from "./pages/seller/SellerOrderDetail";
import type { ReactNode } from "react";

function Guard({ role, children }: { role: "owner" | "seller"; children: ReactNode }) {
  const { data: me, isLoading } = useMe();
  const location = useLocation();
  if (isLoading) return <p className="center muted">Loading…</p>;
  if (!me?.authenticated) return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  if (me.role === "owner" && (!me.mfa || me.needs_2fa_setup)) return <Navigate to="/setup-2fa" replace />;
  if (me.role !== role) return <Navigate to="/" replace />;
  return <Layout role={role}>{children}</Layout>;
}

function Home() {
  const { data: me, isLoading } = useMe();
  if (isLoading) return <p className="center muted">Loading…</p>;
  if (!me?.authenticated) return <Navigate to="/login" replace />;
  if (me.role === "owner") return <Navigate to={me.mfa ? "/owner" : "/setup-2fa"} replace />;
  if (me.role === "seller") return <Navigate to="/seller" replace />;
  return <p className="center">This account has no panel access.</p>;
}

function AnyRole({ children }: { children: ReactNode }) {
  const { data: me, isLoading } = useMe();
  if (isLoading) return <p className="center muted">Loading…</p>;
  if (!me?.authenticated) return <Navigate to="/login" replace />;
  return <Layout role={me.role === "owner" ? "owner" : "seller"}>{children}</Layout>;
}

export function App() {
  return (
    <Routes>
      <Route path="/" element={<Home />} />
      <Route path="/login" element={<LoginPage />} />
      <Route path="/invite" element={<InvitePage />} />
      <Route path="/setup-2fa" element={<TwoFactorSetupPage />} />
      <Route path="/account" element={<AnyRole><AccountPage /></AnyRole>} />

      <Route path="/owner" element={<Guard role="owner"><OwnerDashboard /></Guard>} />
      <Route path="/owner/orders" element={<Guard role="owner"><OwnerOrders /></Guard>} />
      <Route path="/owner/orders/:id" element={<Guard role="owner"><OwnerOrderDetailPage /></Guard>} />
      <Route path="/owner/sellers" element={<Guard role="owner"><OwnerSellers /></Guard>} />
      <Route path="/owner/applications" element={<Guard role="owner"><OwnerApplications /></Guard>} />
      <Route path="/owner/products" element={<Guard role="owner"><OwnerProducts /></Guard>} />
      <Route path="/owner/stock" element={<Guard role="owner"><OwnerStock /></Guard>} />
      <Route path="/owner/interest" element={<Guard role="owner"><InterestPage scope="owner" /></Guard>} />
      <Route path="/owner/notifications" element={<Guard role="owner"><OwnerNotifications /></Guard>} />

      <Route path="/seller" element={<Guard role="seller"><SellerOrders /></Guard>} />
      <Route path="/seller/orders/:id" element={<Guard role="seller"><SellerOrderDetailPage /></Guard>} />
      <Route path="/seller/interest" element={<Guard role="seller"><InterestPage scope="seller" /></Guard>} />

      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
