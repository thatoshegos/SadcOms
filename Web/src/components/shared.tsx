import React from 'react';
import type { OrderStatus } from '../types';
import { STATUS_COLORS } from '../types';

// ─── Loading spinner ─────────────────────────────────────────────────────────
export const Spinner: React.FC<{ size?: number }> = ({ size = 24 }) => (
  <div
    style={{
      width: size, height: size,
      border: `3px solid #e5e7eb`,
      borderTopColor: '#3b82f6',
      borderRadius: '50%',
      animation: 'spin 0.7s linear infinite',
      display: 'inline-block',
    }}
  />
);

// ─── Error alert ─────────────────────────────────────────────────────────────
export const ErrorAlert: React.FC<{
  message: string;
  validationErrors?: Record<string, string[]> | null;
}> = ({ message, validationErrors }) => (
  <div style={{
    background: '#fef2f2', border: '1px solid #fca5a5',
    borderRadius: 6, padding: '12px 16px', marginBottom: 16, color: '#991b1b'
  }}>
    <strong>Error:</strong> {message}
    {validationErrors && (
      <ul style={{ margin: '8px 0 0', paddingLeft: 20 }}>
        {Object.entries(validationErrors).flatMap(([field, msgs]) =>
          msgs.map((msg, i) => <li key={`${field}-${i}`}><strong>{field}:</strong> {msg}</li>)
        )}
      </ul>
    )}
  </div>
);

// ─── Status badge ─────────────────────────────────────────────────────────────
export const StatusBadge: React.FC<{ status: OrderStatus }> = ({ status }) => (
  <span style={{
    background: STATUS_COLORS[status] + '22',
    color: STATUS_COLORS[status],
    border: `1px solid ${STATUS_COLORS[status]}55`,
    padding: '2px 10px', borderRadius: 20,
    fontSize: 12, fontWeight: 600,
  }}>
    {status}
  </span>
);

// ─── Pagination controls ──────────────────────────────────────────────────────
export const Pagination: React.FC<{
  page: number;
  totalPages: number;
  totalCount: number;
  pageSize: number;
  onPageChange: (p: number) => void;
}> = ({ page, totalPages, totalCount, pageSize, onPageChange }) => (
  <div style={{ display: 'flex', alignItems: 'center', gap: 12, marginTop: 16 }}>
    <button
      onClick={() => onPageChange(page - 1)}
      disabled={page <= 1}
      style={btnStyle}
    >
      ← Prev
    </button>
    <span style={{ fontSize: 13, color: '#6b7280' }}>
      Page {page} of {totalPages} &nbsp;({totalCount} total)
    </span>
    <button
      onClick={() => onPageChange(page + 1)}
      disabled={page >= totalPages}
      style={btnStyle}
    >
      Next →
    </button>
    <span style={{ fontSize: 12, color: '#9ca3af' }}>Showing {pageSize}/page</span>
  </div>
);

const btnStyle: React.CSSProperties = {
  padding: '4px 12px', borderRadius: 6, border: '1px solid #d1d5db',
  background: '#fff', cursor: 'pointer', fontSize: 13,
};

// ─── Card wrapper ─────────────────────────────────────────────────────────────
export const Card: React.FC<{ children: React.ReactNode; style?: React.CSSProperties }> = ({
  children, style
}) => (
  <div style={{
    background: '#fff', borderRadius: 8, border: '1px solid #e5e7eb',
    padding: 20, marginBottom: 16, ...style
  }}>
    {children}
  </div>
);

// ─── Page header ──────────────────────────────────────────────────────────────
export const PageHeader: React.FC<{
  title: string;
  subtitle?: string;
  action?: React.ReactNode;
}> = ({ title, subtitle, action }) => (
  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', marginBottom: 24 }}>
    <div>
      <h1 style={{ margin: 0, fontSize: 24, fontWeight: 700, color: '#111827' }}>{title}</h1>
      {subtitle && <p style={{ margin: '4px 0 0', color: '#6b7280', fontSize: 14 }}>{subtitle}</p>}
    </div>
    {action}
  </div>
);

// ─── Table helpers ────────────────────────────────────────────────────────────
export const Table: React.FC<{ children: React.ReactNode }> = ({ children }) => (
  <div style={{ overflowX: 'auto' }}>
    <table style={{
      width: '100%', borderCollapse: 'collapse', fontSize: 14
    }}>
      {children}
    </table>
  </div>
);

export const Th: React.FC<{ children: React.ReactNode }> = ({ children }) => (
  <th style={{
    textAlign: 'left', padding: '10px 12px',
    borderBottom: '2px solid #e5e7eb', color: '#374151', fontWeight: 600,
    background: '#f9fafb', fontSize: 12, textTransform: 'uppercase', letterSpacing: '0.05em'
  }}>
    {children}
  </th>
);

export const Td: React.FC<{ children: React.ReactNode; mono?: boolean }> = ({ children, mono }) => (
  <td style={{
    padding: '10px 12px', borderBottom: '1px solid #f3f4f6', verticalAlign: 'middle',
    fontFamily: mono ? 'monospace' : undefined,
  }}>
    {children}
  </td>
);

// ─── Primary button ───────────────────────────────────────────────────────────
export const Button: React.FC<{
  children: React.ReactNode;
  onClick?: () => void;
  type?: 'button' | 'submit';
  variant?: 'primary' | 'secondary' | 'danger';
  disabled?: boolean;
  size?: 'sm' | 'md';
}> = ({ children, onClick, type = 'button', variant = 'primary', disabled, size = 'md' }) => {
  const colors = {
    primary: { bg: '#3b82f6', color: '#fff', border: '#3b82f6', hover: '#2563eb' },
    secondary: { bg: '#fff', color: '#374151', border: '#d1d5db', hover: '#f9fafb' },
    danger: { bg: '#ef4444', color: '#fff', border: '#ef4444', hover: '#dc2626' },
  };
  const c = colors[variant];
  return (
    <button
      type={type}
      onClick={onClick}
      disabled={disabled}
      style={{
        background: c.bg, color: c.color, border: `1px solid ${c.border}`,
        padding: size === 'sm' ? '4px 10px' : '8px 16px',
        borderRadius: 6, cursor: disabled ? 'not-allowed' : 'pointer',
        fontWeight: 500, fontSize: size === 'sm' ? 12 : 14,
        opacity: disabled ? 0.6 : 1,
        transition: 'background 0.15s',
      }}
    >
      {children}
    </button>
  );
};

// ─── Form field ───────────────────────────────────────────────────────────────
export const Field: React.FC<{
  label: string;
  error?: string;
  required?: boolean;
  children: React.ReactNode;
}> = ({ label, error, required, children }) => (
  <div style={{ marginBottom: 16 }}>
    <label style={{ display: 'block', fontSize: 13, fontWeight: 500, color: '#374151', marginBottom: 4 }}>
      {label}{required && <span style={{ color: '#ef4444' }}> *</span>}
    </label>
    {children}
    {error && <p style={{ margin: '4px 0 0', fontSize: 12, color: '#ef4444' }}>{error}</p>}
  </div>
);

export const Input: React.FC<React.InputHTMLAttributes<HTMLInputElement>> = (props) => (
  <input
    {...props}
    style={{
      width: '100%', padding: '8px 10px', borderRadius: 6,
      border: '1px solid #d1d5db', fontSize: 14, boxSizing: 'border-box',
      outline: 'none', background: '#fff',
      ...props.style,
    }}
  />
);

export const Select: React.FC<React.SelectHTMLAttributes<HTMLSelectElement>> = (props) => (
  <select
    {...props}
    style={{
      width: '100%', padding: '8px 10px', borderRadius: 6,
      border: '1px solid #d1d5db', fontSize: 14, boxSizing: 'border-box',
      background: '#fff', ...props.style,
    }}
  />
);

// ─── Currency formatter ───────────────────────────────────────────────────────
export const formatCurrency = (amount: number, currency: string): string => {
  try {
    return new Intl.NumberFormat('en-ZA', { style: 'currency', currency, minimumFractionDigits: 2 }).format(amount);
  } catch {
    return `${currency} ${amount.toFixed(2)}`;
  }
};

export const formatDate = (iso: string) =>
  new Date(iso).toLocaleDateString('en-ZA', { year: 'numeric', month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });

// ─── CSS injection ────────────────────────────────────────────────────────────
const style = document.createElement('style');
style.textContent = `
  @keyframes spin { to { transform: rotate(360deg); } }
  * { box-sizing: border-box; }
  body { margin: 0; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif; background: #f9fafb; color: #111827; }
  a { color: #3b82f6; text-decoration: none; }
  a:hover { text-decoration: underline; }
`;
document.head.appendChild(style);
