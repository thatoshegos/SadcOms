import type {
  Customer, CreateCustomerRequest, PagedResult,
  Order, CreateOrderRequest, UpdateOrderStatusRequest,
  ZarReport, FxRate, ApiError,
} from '../types';

const BASE = import.meta.env.VITE_API_URL ?? '';

class ApiException extends Error {
  constructor(public readonly error: ApiError) {
    super(error.detail ?? error.title);
  }
}

async function request<T>(
  path: string,
  options: RequestInit = {},
  idempotencyKey?: string
): Promise<T> {
  const headers: Record<string, string> = {
    'Content-Type': 'application/json',
    ...(options.headers as Record<string, string> | undefined),
  };
  if (idempotencyKey) headers['Idempotency-Key'] = idempotencyKey;

  const res = await fetch(`${BASE}${path}`, { ...options, headers });

  if (!res.ok) {
    let err: ApiError;
    try {
      err = await res.json();
    } catch {
      err = { title: `HTTP ${res.status}`, status: res.status };
    }
    throw new ApiException(err);
  }

  if (res.status === 204) return undefined as unknown as T;
  return res.json();
}

// ─── Customers ────────────────────────────────────────────────────────────────

export const customersApi = {
  create: (body: CreateCustomerRequest, idempotencyKey?: string) =>
    request<Customer>('/api/customers', {
      method: 'POST',
      body: JSON.stringify(body),
    }, idempotencyKey),

  getById: (id: string) =>
    request<Customer>(`/api/customers/${id}`),

  list: (params: { search?: string; page?: number; pageSize?: number }) => {
    const qs = new URLSearchParams();
    if (params.search)   qs.set('search', params.search);
    if (params.page)     qs.set('page', String(params.page));
    if (params.pageSize) qs.set('pageSize', String(params.pageSize));
    return request<PagedResult<Customer>>(`/api/customers?${qs}`);
  },
};

// ─── Orders ───────────────────────────────────────────────────────────────────

export const ordersApi = {
  create: (body: CreateOrderRequest, idempotencyKey?: string) =>
    request<Order>('/api/orders', {
      method: 'POST',
      body: JSON.stringify(body),
    }, idempotencyKey),

  getById: (id: string) =>
    request<Order>(`/api/orders/${id}`),

  list: (params: {
    customerId?: string;
    status?: number;
    page?: number;
    pageSize?: number;
    sort?: string;
  }) => {
    const qs = new URLSearchParams();
    if (params.customerId !== undefined) qs.set('customerId', params.customerId);
    if (params.status !== undefined)     qs.set('status', String(params.status));
    if (params.page)                     qs.set('page', String(params.page));
    if (params.pageSize)                 qs.set('pageSize', String(params.pageSize));
    if (params.sort)                     qs.set('sort', params.sort);
    return request<PagedResult<Order>>(`/api/orders?${qs}`);
  },

  updateStatus: (id: string, body: UpdateOrderStatusRequest, idempotencyKey?: string) =>
    request<Order>(`/api/orders/${id}/status`, {
      method: 'PUT',
      body: JSON.stringify(body),
    }, idempotencyKey),
};

// ─── Reports ─────────────────────────────────────────────────────────────────

export const reportsApi = {
  ordersInZar: (params?: { fromDate?: string; toDate?: string; page?: number }) => {
    const qs = new URLSearchParams();
    if (params?.fromDate) qs.set('fromDate', params.fromDate);
    if (params?.toDate)   qs.set('toDate', params.toDate);
    if (params?.page)     qs.set('page', String(params.page));
    return request<ZarReport>(`/api/reports/orders/zar?${qs}`);
  },

  fxRates: () =>
    request<FxRate[]>('/api/reports/fx-rates'),
};

export { ApiException };
