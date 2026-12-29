import React, { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Activity,
  CandlestickChart,
  ClipboardCheck,
  Clock,
  HeartPulse,
  LayoutDashboard,
  Lock,
  LogOut,
  Menu,
  Receipt,
  RefreshCw,
  ShieldAlert,
  TrendingUp,
  X,
} from 'lucide-react';
import { api } from './lib/api';
import { formatIstTime } from './lib/format';
import type {
  AuthStatus,
  CandlesResponse,
  ConfigResponse,
  FundsResponse,
  HealthResponse,
  OptionChainResponse,
  OrdersResponse,
  OverviewResponse,
  PositionsResponse,
  ProposalsResponse,
  SignalsResponse,
} from './types';
import { OverviewPage } from './pages/OverviewPage';
import { ProposalsPage } from './pages/ProposalsPage';
import { PositionsPage } from './pages/PositionsPage';
import { MarketDataPage } from './pages/MarketDataPage';
import { OrdersSignalsPage } from './pages/OrdersSignalsPage';
import { HealthConfigPage } from './pages/HealthConfigPage';

type TabId = 'overview' | 'proposals' | 'positions' | 'market' | 'orders' | 'health';

const NAV_ITEMS: Array<{ id: TabId; label: string; icon: React.ReactNode }> = [
  { id: 'overview', label: 'Live Desk', icon: <LayoutDashboard size={16} /> },
  { id: 'proposals', label: 'Proposals (HITL)', icon: <ClipboardCheck size={16} /> },
  { id: 'positions', label: 'Positions & P&L', icon: <TrendingUp size={16} /> },
  { id: 'market', label: 'Charts & Options', icon: <CandlestickChart size={16} /> },
  { id: 'orders', label: 'Orders & Signals', icon: <Receipt size={16} /> },
  { id: 'health', label: 'Health & Config', icon: <HeartPulse size={16} /> },
];

const TAB_META: Record<TabId, { title: string; subtitle: string }> = {
  overview: { title: 'Live Trading Command Center', subtitle: 'Real-time execution pipeline, P&L gauges, VIX regime & session clock' },
  proposals: { title: 'HITL Trade Proposals', subtitle: 'Approve Full, Half (50%), or Reject proposals synced with Telegram' },
  positions: { title: 'Positions & P&L Analytics', subtitle: 'Live MTM price ladders, adaptive time-stops, equity curve & trade stats' },
  market: { title: 'Futures Chart & Option Chain', subtitle: 'Candlesticks with VWAP/EMA/BB/KC overlays, RVOL meter & OI analytics' },
  orders: { title: 'Orders & Strategy Signals', subtitle: 'Broker order book, PostgreSQL audit log & V-Squeeze filter analytics' },
  health: { title: 'System Health & Configuration', subtitle: 'All 8 dependency checks, probe latencies, funds & masked runtime config' },
};

interface Toast {
  id: number;
  kind: 'ok' | 'err';
  text: string;
}

export function App() {
  const queryClient = useQueryClient();
  const [tab, setTab] = useState<TabId>('overview');
  const [timeframe, setTimeframe] = useState<string>('5m');
  const [sidebarOpen, setSidebarOpen] = useState(false);
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [sseState, setSseState] = useState<'connecting' | 'live' | 'fallback'>('connecting');
  const [liveOverview, setLiveOverview] = useState<OverviewResponse | null>(null);
  const [busyAction, setBusyAction] = useState<string | null>(null);
  const [busyProposalId, setBusyProposalId] = useState<string | null>(null);
  const [confirmModal, setConfirmModal] = useState<null | 'kill' | 'squareoff'>(null);
  const [killConfirmText, setKillConfirmText] = useState('');
  const [killReason, setKillReason] = useState('');
  const [loginToken, setLoginToken] = useState('');
  const [loginError, setLoginError] = useState('');
  const [toasts, setToasts] = useState<Toast[]>([]);

  // Live 1s clock so every timestamp badge & TTL countdown ticks accurately
  useEffect(() => {
    const id = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, []);

  const pushToast = (kind: 'ok' | 'err', text: string) => {
    const id = Date.now() + Math.random();
    const stamp = formatIstTime(new Date().toISOString());
    setToasts((prev) => [...prev.slice(-3), { id, kind, text: `[${stamp}] ${text}` }]);
    window.setTimeout(() => {
      setToasts((prev) => prev.filter((t) => t.id !== id));
    }, 5000);
  };

  // Auth status check
  const authQuery = useQuery({
    queryKey: ['auth'],
    queryFn: () => api.get<AuthStatus>('/api/v1/auth/status'),
    staleTime: 60_000,
  });

  const canRead = !authQuery.data || !authQuery.data.requireAuthForReads || authQuery.data.authenticated;

  // Queries
  const overviewQuery = useQuery({
    queryKey: ['overview'],
    queryFn: () => api.get<OverviewResponse>('/api/v1/overview'),
    enabled: canRead,
    refetchInterval: sseState === 'live' ? 15_000 : 4_000,
  });

  const healthQuery = useQuery({
    queryKey: ['health'],
    queryFn: () => api.get<HealthResponse>('/api/v1/health'),
    enabled: canRead,
    refetchInterval: 30_000,
  });

  const positionsQuery = useQuery({
    queryKey: ['positions'],
    queryFn: () => api.get<PositionsResponse>('/api/v1/positions?limit=100'),
    enabled: canRead,
    refetchInterval: tab === 'positions' || tab === 'overview' ? 4_000 : 15_000,
  });

  const proposalsQuery = useQuery({
    queryKey: ['proposals'],
    queryFn: () => api.get<ProposalsResponse>('/api/v1/proposals?limit=50'),
    enabled: canRead,
    refetchInterval: tab === 'proposals' || tab === 'overview' ? 3_000 : 15_000,
  });

  const candlesQuery = useQuery({
    queryKey: ['candles', timeframe],
    queryFn: () => api.get<CandlesResponse>(`/api/v1/candles?timeframe=${timeframe}&limit=160`),
    enabled: canRead && tab === 'market',
    refetchInterval: 10_000,
  });

  const optionChainQuery = useQuery({
    queryKey: ['option-chain'],
    queryFn: () => api.get<OptionChainResponse>('/api/v1/option-chain'),
    enabled: canRead && tab === 'market',
    refetchInterval: 15_000,
  });

  const ordersQuery = useQuery({
    queryKey: ['orders'],
    queryFn: () => api.get<OrdersResponse>('/api/v1/orders?limit=100'),
    enabled: canRead && tab === 'orders',
    refetchInterval: 10_000,
  });

  const signalsQuery = useQuery({
    queryKey: ['signals'],
    queryFn: () => api.get<SignalsResponse>('/api/v1/signals?limit=100'),
    enabled: canRead && tab === 'orders',
    refetchInterval: 10_000,
  });

  const fundsQuery = useQuery({
    queryKey: ['funds'],
    queryFn: () => api.get<FundsResponse>('/api/v1/funds'),
    enabled: canRead && (tab === 'overview' || tab === 'health'),
    refetchInterval: 30_000,
  });

  const configQuery = useQuery({
    queryKey: ['config'],
    queryFn: () => api.get<ConfigResponse>('/api/v1/config'),
    enabled: canRead && tab === 'health',
    staleTime: 60_000,
  });

  // SSE stream for real-time overview updates
  useEffect(() => {
    if (!canRead) return;
    let closed = false;
    setSseState('connecting');

    const es = new EventSource('/api/v1/stream', { withCredentials: true });
    es.addEventListener('overview', (evt) => {
      if (closed) return;
      try {
        const parsed = JSON.parse((evt as MessageEvent).data) as OverviewResponse;
        setLiveOverview(parsed);
        setSseState('live');
      } catch {
        // ignore malformed chunk
      }
    });
    es.onerror = () => {
      if (!closed) setSseState('fallback');
    };

    return () => {
      closed = true;
      es.close();
    };
  }, [canRead]);

  const overview = (() => {
    if (liveOverview && overviewQuery.data) {
      return new Date(liveOverview.generatedAtUtc).getTime() >= new Date(overviewQuery.data.generatedAtUtc).getTime()
        ? liveOverview
        : overviewQuery.data;
    }
    return liveOverview ?? overviewQuery.data;
  })();

  const refreshAll = () => {
    queryClient.invalidateQueries();
    pushToast('ok', 'Dashboard data refreshed.');
  };

  const handleLogin = async (e: React.FormEvent) => {
    e.preventDefault();
    setLoginError('');
    try {
      await api.post('/api/v1/auth/login', { token: loginToken });
      setLoginToken('');
      await authQuery.refetch();
      queryClient.invalidateQueries();
    } catch (err) {
      setLoginError(err instanceof Error ? err.message : 'Login failed');
    }
  };

  const handleLogout = async () => {
    await api.post('/api/v1/auth/logout');
    await authQuery.refetch();
    setLiveOverview(null);
  };

  const handleSync = async () => {
    setBusyAction('sync');
    try {
      const res = await api.post<{ succeeded: boolean; instrumentsCount: number }>('/api/v1/system/sync');
      pushToast(res.succeeded ? 'ok' : 'err', res.succeeded ? `Synced ${res.instrumentsCount.toLocaleString('en-IN')} instruments.` : 'Sync failed — check Dhan credentials/logs.');
      queryClient.invalidateQueries({ queryKey: ['overview'] });
      queryClient.invalidateQueries({ queryKey: ['candles'] });
      queryClient.invalidateQueries({ queryKey: ['health'] });
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Sync failed');
    } finally {
      setBusyAction(null);
    }
  };

  const handleRefreshHealth = async () => {
    setBusyAction('health');
    try {
      const fresh = await api.get<HealthResponse>('/api/v1/health?refresh=true');
      queryClient.setQueryData(['health'], fresh);
      pushToast('ok', `Health re-checked: ${fresh.status.toUpperCase()}`);
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Health refresh failed');
    } finally {
      setBusyAction(null);
    }
  };

  const handleRefreshFunds = async () => {
    setBusyAction('funds');
    try {
      const fresh = await api.get<FundsResponse>('/api/v1/funds?refresh=true');
      queryClient.setQueryData(['funds'], fresh);
      pushToast(fresh.available ? 'ok' : 'err', fresh.available ? 'DhanHQ funds refreshed.' : (fresh.message ?? 'Funds unavailable.'));
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Funds refresh failed');
    } finally {
      setBusyAction(null);
    }
  };

  const handleDecision = async (proposalId: string, action: 'approve' | 'half' | 'reject') => {
    setBusyProposalId(proposalId);
    try {
      const res = await api.post<{ status: string; decisionNotes?: string }>(`/api/v1/proposals/${proposalId}/decision`, { action });
      pushToast('ok', `Proposal ${action.toUpperCase()} → ${res.status ?? 'updated'}`);
      queryClient.invalidateQueries({ queryKey: ['proposals'] });
      queryClient.invalidateQueries({ queryKey: ['positions'] });
      queryClient.invalidateQueries({ queryKey: ['overview'] });
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Proposal decision failed');
    } finally {
      setBusyProposalId(null);
    }
  };

  const executeSquareOff = async () => {
    setConfirmModal(null);
    setBusyAction('squareoff');
    try {
      const res = await api.post<{ squaredOffCount: number }>('/api/v1/positions/squareoff');
      pushToast('ok', `Manual square-off completed for ${res.squaredOffCount} position(s).`);
      queryClient.invalidateQueries({ queryKey: ['positions'] });
      queryClient.invalidateQueries({ queryKey: ['overview'] });
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Square-off failed');
    } finally {
      setBusyAction(null);
    }
  };

  const executeKill = async () => {
    if (killConfirmText.trim().toUpperCase() !== 'KILL') return;
    setConfirmModal(null);
    setBusyAction('kill');
    try {
      await api.post('/api/v1/system/kill', { reason: killReason || 'Web dashboard emergency kill switch' });
      setKillConfirmText('');
      setKillReason('');
      pushToast('ok', 'Emergency kill switch activated — system halted.');
      queryClient.invalidateQueries({ queryKey: ['overview'] });
      queryClient.invalidateQueries({ queryKey: ['positions'] });
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Kill switch failed');
    } finally {
      setBusyAction(null);
    }
  };

  const handleResume = async () => {
    setBusyAction('resume');
    try {
      await api.post('/api/v1/system/resume');
      pushToast('ok', 'System resumed — halt flag cleared.');
      queryClient.invalidateQueries({ queryKey: ['overview'] });
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Resume failed');
    } finally {
      setBusyAction(null);
    }
  };

  // Auth gate screen
  if (authQuery.data?.requireAuthForReads && !authQuery.data.authenticated) {
    return (
      <div className="modal-backdrop">
        <form className="modal" onSubmit={handleLogin}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
            <div className="brand-mark"><Lock size={17} /></div>
            <div>
              <h3 style={{ margin: 0 }}>AgentMark Dashboard</h3>
              <p style={{ fontSize: 12 }}>Authentication required to access live trading data</p>
            </div>
          </div>
          <input
            type="password"
            className="input"
            placeholder="Enter DASHBOARD_AUTH_TOKEN"
            value={loginToken}
            onChange={(e) => setLoginToken(e.target.value)}
            autoFocus
          />
          {loginError && <div className="banner danger" style={{ padding: '8px 12px' }}>{loginError}</div>}
          <button type="submit" className="btn btn-primary">Unlock Dashboard</button>
        </form>
      </div>
    );
  }

  const pendingBadge = overview?.activity.pendingProposalsCount ?? 0;
  const openPosBadge = overview?.risk.openPositions ?? 0;

  return (
    <div className="app-shell">
      <div className={`sidebar-backdrop ${sidebarOpen ? 'open' : ''}`} onClick={() => setSidebarOpen(false)} />

      <aside className={`sidebar ${sidebarOpen ? 'open' : ''}`}>
        <div className="brand">
          <div className="brand-mark"><Activity size={18} /></div>
          <div>
            <div className="brand-title">AgentMark</div>
            <div className="brand-sub">DhanHQ Option Agent</div>
          </div>
        </div>

        <div className="nav-section-label">Command Center</div>
        <nav className="nav-list">
          {NAV_ITEMS.map((item) => (
            <button
              key={item.id}
              className={`nav-btn ${tab === item.id ? 'active' : ''}`}
              onClick={() => {
                setTab(item.id);
                setSidebarOpen(false);
              }}
            >
              {item.icon}
              <span>{item.label}</span>
              {item.id === 'proposals' && pendingBadge > 0 && <span className="nav-badge">{pendingBadge}</span>}
              {item.id === 'positions' && openPosBadge > 0 && <span className="nav-badge green">{openPosBadge}</span>}
            </button>
          ))}
        </nav>

        <div className="sidebar-footer">
          <div className="stream-indicator">
            <span className={`pulse-dot ${sseState === 'live' ? 'live' : sseState === 'fallback' ? 'warn' : ''}`} />
            <span>{sseState === 'live' ? 'SSE Live Stream' : sseState === 'fallback' ? 'Polling Mode' : 'Connecting…'}</span>
          </div>
          {overview && (
            <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
              <span className={`badge ${overview.executionMode === 'LIVE' ? 'red' : 'blue'}`}>{overview.executionMode}</span>
              <span className={`badge ${overview.isSystemHalted ? 'red' : 'green'}`}>
                {overview.isSystemHalted ? 'HALTED' : 'ACTIVE'}
              </span>
            </div>
          )}
          {authQuery.data?.authRequired && authQuery.data.authenticated && (
            <button className="btn btn-sm" onClick={handleLogout}>
              <LogOut size={12} /> Sign Out
            </button>
          )}
        </div>
      </aside>

      <div className="main-area">
        <header className="topbar">
          <div className="topbar-left">
            <button className="menu-toggle" onClick={() => setSidebarOpen((v) => !v)} aria-label="Toggle navigation">
              {sidebarOpen ? <X size={18} /> : <Menu size={18} />}
            </button>
            <div>
              <h1 className="page-title">{TAB_META[tab].title}</h1>
              <div className="page-sub">{TAB_META[tab].subtitle}</div>
            </div>
          </div>
          <div className="topbar-right">
            <div className="clock-chip" title="Live IST Clock">
              <Clock size={12} />
              <span>{formatIstTime(new Date(nowMs).toISOString())}</span>
            </div>
            <button className="btn btn-sm" onClick={refreshAll}>
              <RefreshCw size={12} /> Refresh
            </button>
          </div>
        </header>

        <main className="content">
          {overviewQuery.isError && !overview && (
            <div className="banner danger">
              <span>Unable to reach AgentMark backend API (/api/v1/overview). Ensure TradingAgent.Host is running.</span>
              <button className="btn btn-sm" onClick={refreshAll}>Retry</button>
            </div>
          )}

          {tab === 'overview' && overview && (
            <OverviewPage
              overview={overview}
              health={healthQuery.data}
              funds={fundsQuery.data}
              nowMs={nowMs}
              busyAction={busyAction}
              onSync={handleSync}
              onRefreshHealth={handleRefreshHealth}
              onSquareOff={() => setConfirmModal('squareoff')}
              onKill={() => setConfirmModal('kill')}
              onResume={handleResume}
              onNavigate={(next) => setTab(next as TabId)}
            />
          )}

          {tab === 'overview' && !overview && !overviewQuery.isError && (
            <div className="card empty-state" style={{ padding: 48 }}>
              <Activity size={28} className="muted" />
              <span>Connecting to AgentMark live telemetry…</span>
            </div>
          )}

          {tab === 'proposals' && (
            <ProposalsPage
              data={proposalsQuery.data}
              nowMs={nowMs}
              busyProposalId={busyProposalId}
              onDecision={handleDecision}
            />
          )}

          {tab === 'positions' && (
            <PositionsPage
              data={positionsQuery.data}
              nowMs={nowMs}
              busyAction={busyAction}
              onSquareOff={() => setConfirmModal('squareoff')}
            />
          )}

          {tab === 'market' && (
            <MarketDataPage
              candles={candlesQuery.data}
              optionChain={optionChainQuery.data}
              timeframe={timeframe}
              onTimeframeChange={setTimeframe}
              nowMs={nowMs}
              onSync={handleSync}
              busyAction={busyAction}
            />
          )}

          {tab === 'orders' && (
            <OrdersSignalsPage
              orders={ordersQuery.data}
              signals={signalsQuery.data}
              nowMs={nowMs}
            />
          )}

          {tab === 'health' && (
            <HealthConfigPage
              health={healthQuery.data}
              funds={fundsQuery.data}
              config={configQuery.data}
              nowMs={nowMs}
              busyAction={busyAction}
              onRefreshHealth={handleRefreshHealth}
              onRefreshFunds={handleRefreshFunds}
            />
          )}
        </main>
      </div>

      {/* Confirm Square-Off Modal */}
      {confirmModal === 'squareoff' && (
        <div className="modal-backdrop">
          <div className="modal">
            <h3>Confirm Manual Square-Off</h3>
            <p>
              This immediately exits all <strong>{openPosBadge} open position(s)</strong> at market price.
              The system will remain active (use Kill Switch to also halt new entries).
            </p>
            <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8 }}>
              <button className="btn" onClick={() => setConfirmModal(null)}>Cancel</button>
              <button className="btn btn-amber" onClick={executeSquareOff}>Confirm Square Off</button>
            </div>
          </div>
        </div>
      )}

      {/* Double-Confirm Emergency Kill Switch Modal */}
      {confirmModal === 'kill' && (
        <div className="modal-backdrop">
          <div className="modal">
            <h3 style={{ display: 'flex', alignItems: 'center', gap: 8, color: 'var(--red)' }}>
              <ShieldAlert size={18} /> Emergency Kill Switch
            </h3>
            <p>
              Halts trading immediately, cancels pending broker orders, and squares off all open positions.
              Type <strong>KILL</strong> below to confirm.
            </p>
            <input
              className="input"
              placeholder="Optional reason (e.g. News spike)"
              value={killReason}
              onChange={(e) => setKillReason(e.target.value)}
            />
            <input
              className="input"
              placeholder="Type KILL to confirm"
              value={killConfirmText}
              onChange={(e) => setKillConfirmText(e.target.value)}
              autoFocus
            />
            <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8 }}>
              <button className="btn" onClick={() => { setConfirmModal(null); setKillConfirmText(''); }}>Cancel</button>
              <button
                className="btn btn-danger-solid"
                disabled={killConfirmText.trim().toUpperCase() !== 'KILL'}
                onClick={executeKill}
              >
                Activate Kill Switch
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Toasts */}
      <div className="toast-stack">
        {toasts.map((t) => (
          <div key={t.id} className={`toast ${t.kind}`}>{t.text}</div>
        ))}
      </div>
    </div>
  );
}

export default App;
