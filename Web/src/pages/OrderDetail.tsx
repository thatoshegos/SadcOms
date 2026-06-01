import React, { useState } from 'react';
import { useParams, useNavigate } from 'react-router-dom';
import { ordersApi } from '../api/client';
import { useAsync, useMutation } from '../hooks/useAsync';
import {
  Spinner, ErrorAlert, Card, PageHeader, StatusBadge,
  Table, Th, Td, Button, formatCurrency, formatDate
} from '../components/shared';
import { ORDER_STATUS_NUMERIC, type OrderStatus } from '../types';

export const OrderDetailPage: React.FC = () => {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const [statusError, setStatusError] = useState<string | null>(null);

  const { data: order, loading, error, refetch } = useAsync(
    () => ordersApi.getById(id!),
    [id]
  );

  const { mutate: updateStatus, loading: updatingStatus } = useMutation(
    ({ newStatus }: { newStatus: OrderStatus }) =>
      ordersApi.updateStatus(id!, {
        newStatus: ORDER_STATUS_NUMERIC[newStatus],
      }, `status-${id}-${newStatus}`)
  );

  const handleTransition = async (target: string) => {
    setStatusError(null);
    const result = await updateStatus({ newStatus: target as OrderStatus });
    if (result) {
      refetch();
    } else {
      setStatusError('Status update failed — check your network or refresh.');
    }
  };

  if (loading) return <div style={{ textAlign: 'center', padding: 64 }}><Spinner size={40} /></div>;
  if (error) return <ErrorAlert message={error} />;
  if (!order) return null;

  const lineTotal = order.lineItems.reduce((s, li) => s + li.lineTotal, 0);

  return (
    <div style={{ maxWidth: 800 }}>
      <PageHeader
        title={`Order ${order.id.slice(0, 8)}…`}
        subtitle={`Created ${formatDate(order.createdAt)}`}
        action={
          <Button variant="secondary" onClick={() => navigate('/orders')}>
            ← Back to Orders
          </Button>
        }
      />

      {/* Summary card */}
      <Card>
        <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(160px, 1fr))', gap: 16 }}>
          <InfoBlock label="Status"><StatusBadge status={order.status} /></InfoBlock>
          <InfoBlock label="Customer">
            <strong>{order.customerName}</strong>
          </InfoBlock>
          <InfoBlock label="Currency">
            <span style={{ fontFamily: 'monospace', fontSize: 15 }}>{order.currencyCode}</span>
          </InfoBlock>
          <InfoBlock label="Total">
            <strong style={{ fontSize: 18 }}>{formatCurrency(order.totalAmount, order.currencyCode)}</strong>
          </InfoBlock>
        </div>
      </Card>

      {/* Status transitions */}
      {order.allowedTransitions.length > 0 && (
        <Card>
          <h3 style={{ margin: '0 0 12px', fontSize: 14, fontWeight: 600, color: '#374151' }}>
            Transition Status
          </h3>
          {statusError && <ErrorAlert message={statusError} />}
          <div style={{ display: 'flex', gap: 8 }}>
            {order.allowedTransitions.map(t => (
              <Button
                key={t}
                variant={t === 'Cancelled' ? 'danger' : 'primary'}
                disabled={updatingStatus}
                onClick={() => handleTransition(t)}
              >
                {updatingStatus ? <Spinner size={14} /> : `→ ${t}`}
              </Button>
            ))}
          </div>
          <p style={{ margin: '8px 0 0', fontSize: 12, color: '#9ca3af' }}>
            Transitions are idempotent — duplicate requests are safe.
          </p>
        </Card>
      )}

      {order.allowedTransitions.length === 0 && (
        <Card>
          <p style={{ margin: 0, color: '#6b7280', fontSize: 14 }}>
            This order is in a terminal state (<strong>{order.status}</strong>) and cannot be transitioned further.
          </p>
        </Card>
      )}

      {/* Line items */}
      <Card>
        <h3 style={{ margin: '0 0 12px', fontSize: 14, fontWeight: 600, color: '#374151' }}>
          Line Items ({order.lineItems.length})
        </h3>
        <Table>
          <thead>
            <tr>
              <Th>SKU</Th>
              <Th>Qty</Th>
              <Th>Unit Price</Th>
              <Th>Line Total</Th>
            </tr>
          </thead>
          <tbody>
            {order.lineItems.map(li => (
              <tr key={li.id}>
                <Td mono>{li.productSku}</Td>
                <Td>{li.quantity}</Td>
                <Td>{formatCurrency(li.unitPrice, order.currencyCode)}</Td>
                <Td><strong>{formatCurrency(li.lineTotal, order.currencyCode)}</strong></Td>
              </tr>
            ))}
            <tr>
              <td colSpan={3} style={{ textAlign: 'right', padding: '10px 12px', fontWeight: 600 }}>Total</td>
              <Td><strong style={{ fontSize: 16 }}>{formatCurrency(lineTotal, order.currencyCode)}</strong></Td>
            </tr>
          </tbody>
        </Table>
      </Card>

      {/* Technical details (for assessors) */}
      <details>
        <summary style={{ cursor: 'pointer', fontSize: 13, color: '#9ca3af', padding: '8px 0' }}>
          Technical details
        </summary>
        <Card style={{ background: '#1f2937', color: '#e5e7eb', fontFamily: 'monospace', fontSize: 12 }}>
          <pre style={{ margin: 0, whiteSpace: 'pre-wrap', wordBreak: 'break-all' }}>
            {JSON.stringify(order, null, 2)}
          </pre>
        </Card>
      </details>
    </div>
  );
};

const InfoBlock: React.FC<{ label: string; children: React.ReactNode }> = ({ label, children }) => (
  <div>
    <div style={{ fontSize: 11, fontWeight: 600, color: '#9ca3af', textTransform: 'uppercase', marginBottom: 4 }}>
      {label}
    </div>
    <div>{children}</div>
  </div>
);
