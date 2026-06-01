import React, { useState, useEffect } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { customersApi, ordersApi } from '../api/client';
import { useMutation } from '../hooks/useAsync';
import {
  Card, PageHeader, Field, Input, Select, Button, ErrorAlert, Spinner, formatCurrency
} from '../components/shared';
import type { Customer, CreateOrderLineItemRequest } from '../types';

const DEFAULT_LINE_ITEM: CreateOrderLineItemRequest = { productSku: '', quantity: 1, unitPrice: 0 };

export const CreateOrderPage: React.FC = () => {
  const navigate = useNavigate();
  const [params] = useSearchParams();

  const [customerId, setCustomerId] = useState(params.get('customerId') ?? '');
  const [currencyCode, setCurrencyCode] = useState('');
  const [lineItems, setLineItems] = useState<CreateOrderLineItemRequest[]>([{ ...DEFAULT_LINE_ITEM }]);
  const [customer, setCustomer] = useState<Customer | null>(null);
  const [loadingCustomer, setLoadingCustomer] = useState(false);
  const [customerError, setCustomerError] = useState('');

  const { mutate, loading, error, validationErrors } = useMutation(
    ({ id, key }: { id: string; key: string }) =>
      ordersApi.create({ customerId: id, currencyCode, lineItems }, key)
  );

  // Load customer when customerId changes
  useEffect(() => {
    if (!customerId.match(/^[0-9a-f-]{36}$/i)) { setCustomer(null); return; }
    setLoadingCustomer(true);
    setCustomerError('');
    customersApi.getById(customerId)
      .then(c => {
        setCustomer(c);
        setCurrencyCode(c.acceptedCurrencies[0]);
      })
      .catch(() => { setCustomerError('Customer not found'); setCustomer(null); })
      .finally(() => setLoadingCustomer(false));
  }, [customerId]);

  const setLineItem = (i: number, field: keyof CreateOrderLineItemRequest, value: string | number) =>
    setLineItems(items => items.map((li, idx) => idx === i ? { ...li, [field]: value } : li));

  const addLine = () => setLineItems(items => [...items, { ...DEFAULT_LINE_ITEM }]);
  const removeLine = (i: number) => setLineItems(items => items.filter((_, idx) => idx !== i));

  const computedTotal = lineItems.reduce((sum, li) => sum + li.quantity * li.unitPrice, 0);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const idempotencyKey = `create-order-${customerId}-${Date.now()}`;
    const result = await mutate({ id: customerId, key: idempotencyKey });
    if (result) navigate(`/orders/${result.id}`);
  };

  const fieldError = (name: string) =>
    validationErrors?.[name]?.[0] ?? validationErrors?.[name.toLowerCase()]?.[0];

  return (
    <div style={{ maxWidth: 700 }}>
      <PageHeader title="New Order" subtitle="Create an order for a SADC customer" />

      <Card>
        {error && !validationErrors && <ErrorAlert message={error} />}
        {validationErrors && <ErrorAlert message="Please fix the validation errors below." validationErrors={validationErrors} />}

        <form onSubmit={handleSubmit}>
          {/* Customer */}
          <Field label="Customer ID (GUID)" required error={customerError || fieldError('CustomerId')}>
            <Input
              value={customerId}
              onChange={e => setCustomerId(e.target.value)}
              placeholder="e.g. 11111111-0000-0000-0000-000000000001"
              required
            />
          </Field>

          {loadingCustomer && <div style={{ marginBottom: 12 }}><Spinner size={18} /></div>}

          {customer && (
            <div style={{
              background: '#f0fdf4', border: '1px solid #86efac',
              borderRadius: 6, padding: '10px 14px', marginBottom: 16, fontSize: 13
            }}>
              ✓ <strong>{customer.name}</strong> ({customer.email}) — {customer.countryCode}
              &nbsp;· Accepted currencies: {customer.acceptedCurrencies.join(', ')}
            </div>
          )}

          {/* Currency — limited to what the customer's country accepts */}
          <Field label="Currency" required error={fieldError('CurrencyCode')}>
            {customer ? (
              <Select
                value={currencyCode}
                onChange={e => setCurrencyCode(e.target.value)}
              >
                {customer.acceptedCurrencies.map(c => (
                  <option key={c} value={c}>{c}</option>
                ))}
              </Select>
            ) : (
              <Input
                value={currencyCode}
                onChange={e => setCurrencyCode(e.target.value.toUpperCase())}
                placeholder="e.g. ZAR"
                maxLength={3}
              />
            )}
          </Field>

          {/* Line items */}
          <h3 style={{ margin: '20px 0 12px', fontSize: 14, fontWeight: 600 }}>
            Line Items
          </h3>

          {lineItems.map((li, i) => (
            <div key={i} style={{
              display: 'grid', gridTemplateColumns: '2fr 1fr 1fr auto',
              gap: 8, marginBottom: 8, alignItems: 'flex-end'
            }}>
              <Field label={i === 0 ? 'Product SKU' : ''} error={fieldError(`LineItems[${i}].ProductSku`)}>
                <Input
                  value={li.productSku}
                  onChange={e => setLineItem(i, 'productSku', e.target.value.toUpperCase())}
                  placeholder="e.g. PROD-001"
                  required
                />
              </Field>
              <Field label={i === 0 ? 'Qty' : ''}>
                <Input
                  type="number"
                  min={1}
                  value={li.quantity}
                  onChange={e => setLineItem(i, 'quantity', parseInt(e.target.value) || 1)}
                  required
                />
              </Field>
              <Field label={i === 0 ? 'Unit Price' : ''}>
                <Input
                  type="number"
                  min={0}
                  step="0.01"
                  value={li.unitPrice}
                  onChange={e => setLineItem(i, 'unitPrice', parseFloat(e.target.value) || 0)}
                  required
                />
              </Field>
              <div style={{ paddingBottom: 2 }}>
                {lineItems.length > 1 && (
                  <Button variant="danger" size="sm" onClick={() => removeLine(i)}>✕</Button>
                )}
              </div>
            </div>
          ))}

          <Button variant="secondary" size="sm" onClick={addLine} type="button">
            + Add Line Item
          </Button>

          {/* Total preview */}
          {computedTotal > 0 && (
            <div style={{
              background: '#f9fafb', border: '1px solid #e5e7eb',
              borderRadius: 6, padding: '12px 16px', margin: '16px 0',
              display: 'flex', justifyContent: 'space-between', alignItems: 'center'
            }}>
              <span style={{ fontSize: 13, color: '#6b7280' }}>Computed total (server will recalculate)</span>
              <strong style={{ fontSize: 18 }}>
                {currencyCode ? formatCurrency(computedTotal, currencyCode) : `${computedTotal.toFixed(2)}`}
              </strong>
            </div>
          )}

          <div style={{ display: 'flex', gap: 8, marginTop: 16 }}>
            <Button type="submit" disabled={loading || !customerId || !currencyCode}>
              {loading ? <Spinner size={16} /> : 'Create Order'}
            </Button>
            <Button variant="secondary" onClick={() => navigate('/orders')}>
              Cancel
            </Button>
          </div>
        </form>
      </Card>
    </div>
  );
};
