export interface Me {
  ok: boolean;
  authenticated: boolean;
  user_id?: string;
  email?: string;
  role?: "owner" | "seller" | null;
  seller_id?: string | null;
  mfa?: boolean;
  two_factor_enabled?: boolean;
  needs_2fa_setup?: boolean;
}

export interface SubOrderSummary {
  id: string;
  seller_id: string;
  seller_name: string;
  status: string;
  total: number;
}

export interface OwnerOrderRow {
  order_id: string;
  created_at: string;
  customer_name: string;
  customer_phone: string;
  city: string;
  total: number;
  utm_source: string;
  affiliate: string;
  sub_orders: SubOrderSummary[];
}

export interface Item {
  sku: string;
  name: string;
  qty: number;
  unit_price: number;
  line_total: number;
}

export interface OwnerOrderDetail {
  order: {
    order_id: string;
    created_at: string;
    customer_name: string;
    customer_phone: string;
    customer_email: string;
    city: string;
    address: string;
    car_model: string;
    subtotal: number;
    delivery_total: number;
    total: number;
    utm_source: string;
    affiliate: string;
    page_url: string;
    sub_orders: Array<{
      id: string;
      seller_id: string;
      seller_name: string | null;
      status: string;
      status_reason: string;
      subtotal: number;
      shipping: number;
      total: number;
      delivered_at: string | null;
      items: Item[];
    }>;
  };
  history: Array<{ sub_order_id: string; who: string; action: string; afterJson: string | null; at: string }>;
  notifications: Array<{ id: number; channel: string; status: string; attempts: number; sentVia: string; sentAt: string | null; lastError: string }>;
}

export interface SellerOrderRow {
  id: string;
  created_at: string;
  status: string;
  subtotal: number;
  shipping: number;
  total: number;
  items: number;
  customer_name: string;
  city: string;
}

export interface SellerOrderDetail {
  order: {
    id: string;
    created_at: string;
    status: string;
    status_reason: string;
    delivered_at: string | null;
    subtotal: number;
    shipping: number;
    total: number;
    customer_name: string;
    customer_phone: string;
    city: string;
    address: string;
    car_model: string;
    items: Item[];
    next_statuses: string[];
  };
  history: Array<{ action: string; afterJson: string | null; at: string }>;
}

export interface InterestRow {
  date: string;
  sku: string;
  name: string;
  seller_id: string;
  views: number;
  add_to_cart: number;
  checkout_started: number;
  orders: number;
  whatsapp_clicks: number;
}

export interface SellerRow {
  id: string;
  name: string;
  city: string;
  area: string;
  address: string;
  hours: string;
  status: string;
  whatsapp_e164: string;
  email: string;
  public_whatsapp: string;
  consent_on_file: boolean;
  active_products: number;
  users: Array<{ id: string; email: string; activated: boolean; disabled: boolean }>;
}

export interface ApplicationRow {
  id: number;
  application_id: string;
  shop_name: string;
  contact_person: string;
  phone: string;
  city: string;
  area: string;
  categories: string;
  social_link: string;
  status: string;
  created_at: string;
  decided_at: string | null;
}

export interface NotificationRow {
  id: number;
  order_id: string | null;
  sub_order_id: string | null;
  channel: string;
  status: string;
  attempts: number;
  next_attempt_at: string | null;
  last_error: string;
  created_at: string;
  payload: string;
}
