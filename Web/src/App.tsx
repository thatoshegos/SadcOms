import React from 'react';
import { BrowserRouter, Routes, Route, NavLink, Navigate } from 'react-router-dom';
import { CustomerListPage } from './pages/CustomerList';
import { CreateCustomerPage } from './pages/CreateCustomer';
import { OrderListPage } from './pages/OrderList';
import { CreateOrderPage } from './pages/CreateOrder';
import { OrderDetailPage } from './pages/OrderDetail';
import { ZarReportPage } from './pages/ZarReport';

const NAV_LINKS = [
  { to: '/customers', label: 'Customers' },
  { to: '/orders', label: 'Orders' },
  { to: '/reports/zar', label: 'ZAR Report' },
];

const App: React.FC = () => (
  <BrowserRouter>
    <div style={{ minHeight: '100vh', background: '#f9fafb' }}>
      {/* Top navigation */}
      <nav style={{
        background: '#1e293b', padding: '0 24px',
        display: 'flex', alignItems: 'center', gap: 0,
        borderBottom: '1px solid #334155'
      }}>
        <div style={{ padding: '16px 24px 16px 0', marginRight: 16, borderRight: '1px solid #334155' }}>
          <span style={{ color: '#f1f5f9', fontWeight: 700, fontSize: 16 }}>
            🌍 SADC OMS
          </span>
        </div>
        {NAV_LINKS.map(link => (
          <NavLink
            key={link.to}
            to={link.to}
            style={({ isActive }) => ({
              padding: '18px 16px',
              color: isActive ? '#38bdf8' : '#94a3b8',
              borderBottom: isActive ? '2px solid #38bdf8' : '2px solid transparent',
              fontSize: 14, fontWeight: 500, textDecoration: 'none',
              transition: 'color 0.15s',
            })}
          >
            {link.label}
          </NavLink>
        ))}
        <div style={{ marginLeft: 'auto', display: 'flex', gap: 8, alignItems: 'center' }}>
          <a
            href="/"
            target="_blank"
            style={{ color: '#64748b', fontSize: 12 }}
          >
            Swagger ↗
          </a>
        </div>
      </nav>

      {/* Main content */}
      <main style={{ maxWidth: 1200, margin: '0 auto', padding: '24px 24px' }}>
        <Routes>
          <Route path="/" element={<Navigate to="/customers" replace />} />
          <Route path="/customers" element={<CustomerListPage />} />
          <Route path="/customers/new" element={<CreateCustomerPage />} />
          <Route path="/orders" element={<OrderListPage />} />
          <Route path="/orders/new" element={<CreateOrderPage />} />
          <Route path="/orders/:id" element={<OrderDetailPage />} />
          <Route path="/reports/zar" element={<ZarReportPage />} />
          <Route path="*" element={
            <div style={{ textAlign: 'center', padding: 64, color: '#9ca3af' }}>
              <h2>404 — Page not found</h2>
            </div>
          } />
        </Routes>
      </main>
    </div>
  </BrowserRouter>
);

export default App;
