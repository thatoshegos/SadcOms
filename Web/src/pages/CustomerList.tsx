import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { customersApi } from '../api/client';
import { useAsync } from '../hooks/useAsync';
import {
  Spinner, ErrorAlert, Pagination, Card, PageHeader,
  Table, Th, Td, Button, Input, formatDate
} from '../components/shared';
import { SADC_COUNTRIES } from '../types';

export const CustomerListPage: React.FC = () => {
  const [search, setSearch] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [page, setPage] = useState(1);

  const { data, loading, error } = useAsync(
    () => customersApi.list({ search: debouncedSearch, page, pageSize: 20 }),
    [debouncedSearch, page]
  );

  const handleSearch = (e: React.ChangeEvent<HTMLInputElement>) => {
    setSearch(e.target.value);
    setPage(1);
    // Simple debounce
    clearTimeout((window as unknown as { _st?: ReturnType<typeof setTimeout> })._st);
    (window as unknown as { _st?: ReturnType<typeof setTimeout> })._st = setTimeout(() => setDebouncedSearch(e.target.value), 350);
  };

  return (
    <div>
      <PageHeader
        title="Customers"
        subtitle="Manage SADC customers"
        action={<Link to="/customers/new"><Button>+ New Customer</Button></Link>}
      />

      <Card>
        <Input
          placeholder="Search by name, email, or country code…"
          value={search}
          onChange={handleSearch}
          style={{ maxWidth: 400, marginBottom: 16 }}
        />

        {loading && <div style={{ textAlign: 'center', padding: 32 }}><Spinner /></div>}
        {error && <ErrorAlert message={error} />}

        {data && (
          <>
            <Table>
              <thead>
                <tr>
                  <Th>Name</Th>
                  <Th>Email</Th>
                  <Th>Country</Th>
                  <Th>Currencies</Th>
                  <Th>Created</Th>
                  <Th>Actions</Th>
                </tr>
              </thead>
              <tbody>
                {data.items.length === 0 && (
                  <tr>
                    <td colSpan={6} style={{ textAlign: 'center', padding: 32, color: '#9ca3af' }}>
                      No customers found
                    </td>
                  </tr>
                )}
                {data.items.map(c => (
                  <tr key={c.id}>
                    <Td><strong>{c.name}</strong></Td>
                    <Td>{c.email}</Td>
                    <Td>
                      <span style={{
                        background: '#dbeafe', color: '#1e40af',
                        padding: '2px 8px', borderRadius: 4, fontSize: 12, fontWeight: 600
                      }}>
                        {c.countryCode}
                      </span>
                      {' '}
                      <span style={{ color: '#6b7280', fontSize: 13 }}>
                        {SADC_COUNTRIES[c.countryCode] ?? c.countryCode}
                      </span>
                    </Td>
                    <Td>
                      {c.acceptedCurrencies.map(cur => (
                        <span key={cur} style={{
                          display: 'inline-block', marginRight: 4,
                          background: '#f3f4f6', padding: '1px 6px',
                          borderRadius: 4, fontSize: 11, fontFamily: 'monospace'
                        }}>
                          {cur}
                        </span>
                      ))}
                    </Td>
                    <Td>{formatDate(c.createdAt)}</Td>
                    <Td>
                      <Link to={`/orders/new?customerId=${c.id}`}>
                        <Button size="sm" variant="secondary">New Order</Button>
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
