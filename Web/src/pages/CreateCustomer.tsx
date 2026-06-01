import React, { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { customersApi } from '../api/client';
import { useMutation } from '../hooks/useAsync';
import {
  Card, PageHeader, Field, Input, Select, Button, ErrorAlert, Spinner
} from '../components/shared';
import { SADC_COUNTRIES } from '../types';

export const CreateCustomerPage: React.FC = () => {
  const navigate = useNavigate();
  const [form, setForm] = useState({ name: '', email: '', countryCode: 'ZA' });
  const { mutate, loading, error, validationErrors } = useMutation(customersApi.create);

  const set = (k: keyof typeof form) => (
    e: React.ChangeEvent<HTMLInputElement | HTMLSelectElement>
  ) => setForm(f => ({ ...f, [k]: e.target.value }));

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const result = await mutate({ ...form, countryCode: form.countryCode.toUpperCase() });
    if (result) navigate('/customers');
  };

  const fieldError = (field: string) =>
    validationErrors?.[field]?.[0] ?? validationErrors?.[field.toLowerCase()]?.[0];

  return (
    <div style={{ maxWidth: 500 }}>
      <PageHeader title="New Customer" subtitle="Register a SADC customer" />

      <Card>
        {error && !validationErrors && <ErrorAlert message={error} />}

        <form onSubmit={handleSubmit}>
          <Field label="Full Name" required error={fieldError('Name')}>
            <Input
              value={form.name}
              onChange={set('name')}
              placeholder="e.g. Thabo Nkosi"
              required
            />
          </Field>

          <Field label="Email Address" required error={fieldError('Email')}>
            <Input
              type="email"
              value={form.email}
              onChange={set('email')}
              placeholder="thabo@example.co.za"
              required
            />
          </Field>

          <Field label="Country (SADC member)" required error={fieldError('CountryCode')}>
            <Select value={form.countryCode} onChange={set('countryCode')}>
              {Object.entries(SADC_COUNTRIES).map(([code, name]) => (
                <option key={code} value={code}>{code} — {name}</option>
              ))}
            </Select>
          </Field>

          {form.countryCode && (
            <div style={{
              background: '#eff6ff', border: '1px solid #bfdbfe',
              borderRadius: 6, padding: '10px 14px', marginBottom: 16, fontSize: 13
            }}>
              <strong>CMA note:</strong> ZAR is accepted in addition to local currency
              for NA (Namibia), LS (Lesotho), and SZ (Eswatini).
            </div>
          )}

          <div style={{ display: 'flex', gap: 8 }}>
            <Button type="submit" disabled={loading}>
              {loading ? <Spinner size={16} /> : 'Create Customer'}
            </Button>
            <Button variant="secondary" onClick={() => navigate('/customers')}>
              Cancel
            </Button>
          </div>
        </form>
      </Card>
    </div>
  );
};
