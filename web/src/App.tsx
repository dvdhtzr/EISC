import { Outlet, Link } from 'react-router-dom';

export default function App() {
  return (
    <div style={{ fontFamily: 'system-ui, sans-serif', padding: 16 }}>
      <header style={{ borderBottom: '1px solid #ddd', paddingBottom: 8, marginBottom: 16 }}>
        <strong>EISC</strong>
        <span style={{ marginLeft: 12, color: '#777' }}>Agency A / SYNTHETIC / AI OFF</span>
        <nav style={{ float: 'right' }}>
          <Link to="/queue">Queue</Link>
        </nav>
      </header>
      <main>
        <Outlet />
      </main>
    </div>
  );
}
