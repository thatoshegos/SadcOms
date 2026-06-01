import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { ordersApi } from '../api/client';
import { useAsync } from '../hooks/useAsync';
import {
  Spinner, ErrorAlert, Pagination, Card, PageHeader,
  Table, Th, Td, Button, Select, StatusBadge, formatCurrency, formatDate
} from '../components/shared';
import { ORDER_STATUS_NUMERIC } from '../types';

const STATUS_OPTIONS = [
  { value: '', label: 'All statuses' },
  { value: '0', label: 'Pending' },
  { value: '1', label: 'Paid' },
  { value: '2', label: 'Fulfilled' },
  { value: '3', label: 'Cancelled' },
];

const SORT_OPTIONS = [
  { value: 'createdAt', label: 'Newest first' },
  { value: 'totalAmount_desc', label: 'Highest amount' },
  { value: 'totalAmount_asc', label: 'Lowest amount' },
  { value: 'status', label: 'Status' },
];

export const OrderListPage: React.FC = () => {
  const [statusFilter, setStatusFilter] = useState('');
  const [sort, setSort] = useState('createdAt');
  const [page, setPage] = useState(1);

  const { data, loading, error, refetch } = useAsync(
    () => ordersApi.list({
      status: statusFilter !== '' ? Number(statusFilter) : undefined,
      sort,
      page,
      pageSize: 20,
    }),
    [statusFilter, sort, page]
  );

  return (
    <div>
      <PageHeader
        title="Orders"
        subtitle="Manage SADC orders across all currencies"
        action={<Link to="/orders/new"><Button>+ New Order</Button></Link>}
      />

      <Card>
        <div style={{ display: 'flex', gap: 12, marginBottom: 16, flexWrap: 'wrap' }}>
          <div>
            <label style={{ fontSize: 12, fontWeight: 500, display: 'block', marginBottom: 4 }}>Status</label>
            <Select
              value={statusFilter}
              onChange={e => { setStatusFilter(e.target.value); setPage(1); }}
              style={{ width: 160 }}
            >
              {STATUS_OPTIONS.map(o => (
                <option key={o.value} value={o.value}>{o.label}</option>
              ))}
            </Select>
          </div>
          <div>
            <label style={{ fontSize: 12, fontWeight: 500, display: 'block', marginBottom: 4 }}>Sort</label>
            <Select
              value={sort}
              onChange={e => setSort(e.target.value)}
              style={{ width: 180 }}
            >
              {SORT_OPTIONS.map(o => (
                <option key={o.value} value={o.value}>{o.label}</option>
              ))}
            </Select>
          </div>
          <div style={{ display: 'flex', alignItems: 'flex-end' }}>
            <Button variant="secondary" size="sm" onClick={refetch}>Refresh</Button>
          </div>
        </div>

        {loading && <div style={{ textAlign: 'center', padding: 32 }}><Spinner /></div>}
        {error && <ErrorAlert message={error} />}

        {data && (
          <>
            <Table>
              <thead>
                <tr>
                  <Th>Order ID</Th>
                  <Th>Customer</Th>
                  <Th>Status</Th>
                  <Th>Currency</Th>
                  <Th>Total</Th>
                  <Th>Items</Th>
                  <Th>Created</Th>
                  <Th>Actions</Th>
                </tr>
              </thead>
              <tbody>
                {data.items.length === 0 && (
                  <tr>
                    <td colSpan={8} style={{ textAlign: 'center', padding: 32, color: '#9ca3af' }}>
                      No orders found
                    </td>
                  </tr>
                )}
                {data.items.map(o => (
                  <tr key={o.id}>
                    <Td mono>{o.id.slice(0, 8)}…</Td>
                    <Td>{o.customerName}</Td>
                    <Td><StatusBadge status={o.status} /></Td>
                    <Td>
                      <span style={{
                        fontFamily: 'monospace', fontSize: 12,
                        background: '#f3f4f6', padding: '2px 6px', borderRadius: 4
                      }}>
                        {o.currencyCode}
                      </span>
                    </Td>
                    <Td><strong>{formatCurrency(o.totalAmount, o.currencyCode)}</strong></Td>
                    <Td>{o.lineItems.length}</Td>
                    <Td>{formatDate(o.createdAt)}</Td>
                    <Td>
                      <Link to={`/orders/${o.id}`}>
                        <Button size="sm" variant="secondary">View</Button>
                      </Link>
                    </Td>
                  </tr>
                ))}
              </tbody>
            </Table>

            <Pagination
              page={data.page}
              totalPages={data.totalPages}
              totalCount={data.totalCount}
              pageSize={data.pageSize}
              onPageChange={setPage}
            />
          </>
        )}
      </Card>
    </div>
  );
};
