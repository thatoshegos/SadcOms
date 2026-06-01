import React, { useState } from 'react';
import { reportsApi } from '../api/client';
import { useAsync } from '../hooks/useAsync';
import {
  Spinner, ErrorAlert, Card, PageHeader, Table, Th, Td,
  Pagination, formatDate, Button
} from '../components/shared';

export const ZarReportPage: React.FC = () => {
  const [page, setPage] = useState(1);

  const { data, loading, error, refetch } = useAsync(
    () => reportsApi.ordersInZar({ page, }),
    [page]
  );

  return (
    <div>
      <PageHeader
        title="ZAR Conversion Report"
        subtitle="All orders converted to South African Rand"
        action={<Button variant="secondary" onClick={refetch}>Refresh</Button>}
      />

      {data && (
        <Card style={{ background: '#fffbeb', borderColor: '#fcd34d' }}>
          <div style={{ display: 'flex', gap: 32 }}>
            <div>
              <div style={{ fontSize: 11, fontWeight: 600, color: '#92400e', textTransform: 'uppercase' }}>
                Grand Total (ZAR)
              </div>
              <div style={{ fontSize: 28, fontWeight: 700, color: '#92400e' }}>
                R {data.grandTotalZar.toLocaleString('en-ZA', { minimumFractionDigits: 2 })}
              </div>
            </div>
            <div>
              <div style={{ fontSize: 11, fontWeight: 600, color: '#92400e', textTransform: 'uppercase' }}>
                Total Orders
              </div>
              <div style={{ fontSize: 28, fontWeight: 700, color: '#92400e' }}>
                {data.totalCount}
              </div>
            </div>
            <div style={{ fontSize: 12, color: '#78350f', maxWidth: 320, marginLeft: 'auto' }}>
              <strong>Note:</strong> {data.note}
            </div>
          </div>
        </Card>
      )}

      <Card>
        {loading && <div style={{ textAlign: 'center', padding: 32 }}><Spinner /></div>}
        {error && <ErrorAlert message={error} />}

        {data && (
          <>
            <Table>
              <thead>
                <tr>
                  <Th>Order ID</Th>
                  <Th>Date</Th>
                  <Th>Currency</Th>
                  <Th>Original Amount</Th>
                  <Th>FX Rate</Th>
                  <Th>ZAR Amount</Th>
                </tr>
              </thead>
              <tbody>
                {data.items.length === 0 && (
                  <tr>
                    <td colSpan={6} style={{ textAlign: 'center', padding: 32, color: '#9ca3af' }}>
                      No orders found
                    </td>
                  </tr>
                )}
                {data.items.map(item => (
                  <tr key={item.orderId}>
                    <Td mono>{item.orderId.slice(0, 8)}…</Td>
                    <Td>{formatDate(item.orderDate)}</Td>
                    <Td>
                      <span style={{
                        fontFamily: 'monospace', fontSize: 12,
                        background: '#f3f4f6', padding: '2px 6px', borderRadius: 4
                      }}>
                        {item.currencyCode}
                      </span>
                    </Td>
                    <Td>{item.originalAmount.toFixed(2)}</Td>
                    <Td style={{ color: '#6b7280', fontSize: 12 }}>{item.fxRate.toFixed(4)}</Td>
                    <Td>
                      <strong style={{ color: '#92400e' }}>
                        R {item.zarAmount.toLocaleString('en-ZA', { minimumFractionDigits: 2 })}
                      </strong>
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
