// ─── Domain types ────────────────────────────────────────────────────────────

export type OrderStatus = 'Pending' | 'Paid' | 'Fulfilled' | 'Cancelled';

export interface Customer {
  id: string;
  name: string;
  email: string;
  countryCode: string;
  acceptedCurrencies: string[];
  createdAt: string;
}

export interface OrderLineItem {
  id: string;
  productSku: string;
  quantity: number;
  unitPrice: number;
  lineTotal: number;
}

export interface Order {
  id: string;
  customerId: string;
  customerName: string;
  status: OrderStatus;
  statusLabel: string;
  currencyCode: string;
  totalAmount: number;
  createdAt: string;
  lineItems: OrderLineItem[];
  allowedTransitions: string[];
}

// ─── Request bodies ──────────────────────────────────────────────────────────

export interface CreateCustomerRequest {
  name: string;
  email: string;
  countryCode: string;
}

export interface CreateOrderLineItemRequest {
  productSku: string;
  quantity: number;
  unitPrice: number;
}

export interface CreateOrderRequest {
  customerId: string;
  currencyCode: string;
  lineItems: CreateOrderLineItemRequest[];
}

export interface UpdateOrderStatusRequest {
  newStatus: number;
}

// ─── API response wrappers ───────────────────────────────────────────────────

export interface PagedResult<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

export interface ApiError {
  title: string;
  detail?: string;
  status: number;
  errors?: Record<string, string[]>;
}

export interface FxRate {
  fromCurrency: string;
  toCurrency: string;
  rate: number;
  cachedAt: string;
}

export interface ZarReportItem {
  orderId: string;
  currencyCode: string;
  originalAmount: number;
  zarAmount: number;
  fxRate: number;
  orderDate: string;
}

export interface ZarReport {
  items: ZarReportItem[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
  grandTotalZar: number;
  generatedAt: string;
  note: string;
}

// ─── SADC reference data ─────────────────────────────────────────────────────

export const SADC_COUNTRIES: Record<string, string> = {
  ZA: 'South Africa',
  BW: 'Botswana',
  ZW: 'Zimbabwe',
  MZ: 'Mozambique',
  ZM: 'Zambia',
  MW: 'Malawi',
  TZ: 'Tanzania',
  MG: 'Madagascar',
  AO: 'Angola',
  CD: 'DR Congo',
  BI: 'Burundi',
  KM: 'Comoros',
  SC: 'Seychelles',
  MU: 'Mauritius',
  NA: 'Namibia',
  LS: 'Lesotho',
  SZ: 'Eswatini',
};

export const STATUS_COLORS: Record<OrderStatus, string> = {
  Pending: '#f59e0b',
  Paid: '#3b82f6',
  Fulfilled: '#10b981',
  Cancelled: '#ef4444',
};

export const ORDER_STATUS_NUMERIC: Record<OrderStatus, number> = {
  Pending: 0,
  Paid: 1,
  Fulfilled: 2,
  Cancelled: 3,
};
