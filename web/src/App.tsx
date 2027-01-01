import React, { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import {
  Activity,
  BarChart3,
  BriefcaseBusiness,
  CandlestickChart,
  ClipboardCheck,
  Clock,
  Database,
  Globe,
  HeartPulse,
  LayoutDashboard,
  LayoutGrid,
  Lock,
  LogOut,
  Menu,
  Radar,
  Receipt,
  RefreshCw,
  ShieldAlert,
  TrendingUp,
  Trophy,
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
  OrderAuditItem,
  OrdersResponse,
  OverviewResponse,
  Portfolio,
  PortfolioLedgerEntry,
  PortfolioPositionItem,
  PortfolioSummary,
  PerformanceResponse,
  PositionsResponse,
  ProposalsResponse,
  SignalsResponse,
  SystemVersionResponse,
} from './types';
import type {
  BacktestRunResult,
  BacktestRunSummary,
  BreadthResponse,
  MacroSnapshot,
  MarketIndicesResponse,
  NewsItem,
  OiMoverItem,
  ProviderRegistryEntry,
  RiskAssessment,
  ScannerCandidateResult,
  ScannerRunRecord,
  ScannerSummaryItem,
  StrategyDescriptorItem,
  WatchlistDto,
  WatchlistItemDto,
} from './typesUniversal';
import { OverviewPage } from './pages/OverviewPage';
import { ProposalsPage } from './pages/ProposalsPage';
import { PositionsPage } from './pages/PositionsPage';
import { PerformancePage } from './pages/PerformancePage';
import { MarketDataPage } from './pages/MarketDataPage';
import { OrdersSignalsPage } from './pages/OrdersSignalsPage';
import { HealthConfigPage } from './pages/HealthConfigPage';
import { MarketHubPage } from './pages/MarketHubPage';
import { ScannersPage } from './pages/ScannersPage';
import { IntelligencePage } from './pages/IntelligencePage';
import { WatchlistsBacktestPage } from './pages/WatchlistsBacktestPage';
import { ProvidersAdminPage } from './pages/ProvidersAdminPage';
import { NseMcpPage } from './pages/NseMcpPage';
import { PortfolioPage } from './pages/PortfolioPage';
import { MarketMapPage, type MarketMapResponse } from './pages/MarketMapPage';

type TabId =
  | 'overview'
  | 'portfolio'
  | 'proposals'
  | 'positions'
  | 'performance'
  | 'market'
  | 'orders'
  | 'health'
  | 'ume-market'
  | 'ume-market-map'
  | 'ume-nse-mcp'
  | 'ume-scanners'
  | 'ume-intel'
  | 'ume-watchlists'
  | 'ume-admin';

const TRADING_NAV: Array<{ id: TabId; label: string; icon: React.ReactNode }> = [
  { id: 'overview', label: 'Live Desk', icon: <LayoutDashboard size={16} /> },
  { id: 'portfolio', label: 'Portfolios', icon: <BriefcaseBusiness size={16} /> },
  { id: 'proposals', label: 'Proposals (HITL)', icon: <ClipboardCheck size={16} /> },
  { id: 'positions', label: 'Positions & P&L', icon: <TrendingUp size={16} /> },
  { id: 'performance', label: 'Performance', icon: <Trophy size={16} /> },
  { id: 'market', label: 'Charts & Options', icon: <CandlestickChart size={16} /> },
  { id: 'orders', label: 'Orders & Signals', icon: <Receipt size={16} /> },
  { id: 'health', label: 'Health & Config', icon: <HeartPulse size={16} /> },
];

const UME_NAV: Array<{ id: TabId; label: string; icon: React.ReactNode }> = [
  { id: 'ume-market', label: 'Market Hub & SMC', icon: <BarChart3 size={16} /> },
  { id: 'ume-market-map', label: 'Market Map', icon: <LayoutGrid size={16} /> },
  { id: 'ume-nse-mcp', label: 'NSE MCP & Bhavcopy', icon: <Database size={16} /> },
  { id: 'ume-scanners', label: 'Scanners & Strategies', icon: <Radar size={16} /> },
  { id: 'ume-intel', label: 'News & Macro', icon: <Globe size={16} /> },
  { id: 'ume-watchlists', label: 'Watchlists & Backtest', icon: <Trophy size={16} /> },
  { id: 'ume-admin', label: 'Providers & Admin', icon: <Database size={16} /> },
];

const TAB_META: Record<TabId, { title: string; subtitle: string }> = {
  overview: { title: 'Live Trading Command Center', subtitle: 'Real-time execution pipeline, P&L gauges, VIX regime & session clock' },
  portfolio: { title: 'Portfolio Management', subtitle: 'Manage virtual and real capital, portfolio risk limits, and auditable funding' },
  proposals: { title: 'HITL Trade Proposals', subtitle: 'Approve Full, Half (50%), or Reject proposals synced with Telegram' },
  positions: { title: 'Positions & P&L Analytics', subtitle: 'Live MTM price ladders, adaptive time-stops, equity curve & trade stats' },
  performance: { title: 'Strategy & Trade Performance Evaluation', subtitle: 'Recorded signal gate funnel, net P&L, R-multiples, MFE/MAE, drawdown & expectancy' },
  market: { title: 'Futures Chart & Option Chain', subtitle: 'Candlesticks with VWAP/EMA/BB/KC overlays, RVOL meter & OI analytics' },
  orders: { title: 'Orders & Strategy Signals', subtitle: 'Broker order book, PostgreSQL audit log & full signal gate audit trail' },
  health: { title: 'System Health & Configuration', subtitle: 'All 9 dependency checks, probe latencies, funds & masked runtime config' },
  'ume-market': { title: 'Market Hub, Breadth, Volume Profile & SMC', subtitle: 'NSE trading calendar, DMA participation, POC/VAH/VAL, SMC outputs & OI movers' },
  'ume-market-map': { title: 'Market Map — Live Basket Cards', subtitle: 'Responsive heatmap cards by Nifty, Bank Nifty, or Watchlists with real-time quotes & mini price charts' },
  'ume-nse-mcp': { title: 'Official NSE MCP & Bhavcopy Data', subtitle: 'Free mcp.nseindia.in EOD bhavcopy history, breadth, corporate actions, delayed quotes & tool discovery' },
  'ume-scanners': { title: 'Scanners & Plug-and-Play Strategies', subtitle: 'Enable/disable modular candle strategies & 12 independent market scanners with AI scoring' },
  'ume-intel': { title: 'News, Macro & Geopolitical Intelligence', subtitle: 'Automated official RBI/SEBI RSS, licensed news API, ECB FX, FRED macro & sentiment heatmap' },
  'ume-watchlists': { title: 'Watchlists, Accuracy & Backtesting', subtitle: 'Unified risk calculator, direction-adjusted returns & no-look-ahead-bias backtests' },
  'ume-admin': { title: 'Provider Registry & Admin', subtitle: 'Automated data provider health probes, secret references & scanner schedule toggles' },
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
  const [marketSymbol, setMarketSymbol] = useState<string>('');
  const [perfStrategy, setPerfStrategy] = useState<string>('all');
  const [perfMode, setPerfMode] = useState<string>('all');
  const [marketMapBasket, setMarketMapBasket] = useState<string>('NIFTY50');
  const [liveQuotes, setLiveQuotes] = useState<Record<string, { ltp: number; utc: string }>>({});
  const [sidebarOpen, setSidebarOpen] = useState(false);
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [sseState, setSseState] = useState<'connecting' | 'live' | 'fallback'>('connecting');
  const [hubState, setHubState] = useState<'connecting' | 'live' | 'off'>('connecting');
  const [liveOverview, setLiveOverview] = useState<OverviewResponse | null>(null);
  const [busyAction, setBusyAction] = useState<string | null>(null);
  const [busyProposalId, setBusyProposalId] = useState<string | null>(null);
  const [runningScannerId, setRunningScannerId] = useState<string | null>(null);
  const [selectedRun, setSelectedRun] = useState<ScannerRunRecord | null>(null);
  const [lastBacktest, setLastBacktest] = useState<BacktestRunResult | null>(null);
  const [runningBacktest, setRunningBacktest] = useState(false);
  const [confirmModal, setConfirmModal] = useState<null | 'kill' | 'squareoff' | { type: 'position'; positionId: string }>(null);
  const [killConfirmText, setKillConfirmText] = useState('');
  const [killReason, setKillReason] = useState('');
  const [loginToken, setLoginToken] = useState('');
  const [loginError, setLoginError] = useState('');
  const [toasts, setToasts] = useState<Toast[]>([]);
  const [selectedPortfolioId, setSelectedPortfolioId] = useState<string | null>(null);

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

  const updatePositionProtection = async (positionId: string, stopLoss: number, target: number) => {
    setBusyAction(`protection:${positionId}`);
    try {
      await api.put(`/api/v1/positions/${positionId}/protection`, { stopLoss, target });
      pushToast('ok', 'Position stop loss and target updated.');
      await queryClient.invalidateQueries({ queryKey: ['positions'] });
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Protection update failed');
    } finally { setBusyAction(null); }
  };

  const executePositionSquareOff = async (positionId: string) => {
    setConfirmModal(null);
    setBusyAction(`squareoff:${positionId}`);
    try {
      await api.post(`/api/v1/positions/${positionId}/squareoff`);
      pushToast('ok', 'Position squared off at market price.');
      queryClient.invalidateQueries({ queryKey: ['positions'] });
      queryClient.invalidateQueries({ queryKey: ['overview'] });
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Position square-off failed'); }
    finally { setBusyAction(null); }
  };

  const invalidatePortfolio = () => {
    queryClient.invalidateQueries({ queryKey: ['portfolios'] });
    queryClient.invalidateQueries({ queryKey: ['portfolio-summary'] });
    queryClient.invalidateQueries({ queryKey: ['portfolio-ledger'] });
    queryClient.invalidateQueries({ queryKey: ['overview'] });
    queryClient.invalidateQueries({ queryKey: ['positions'] });
  };

  const handlePortfolioSelect = async (portfolioId: string) => {
    setBusyAction('portfolio-select');
    try {
      await api.post(`/api/v1/portfolios/${portfolioId}/select`);
      setSelectedPortfolioId(portfolioId);
      invalidatePortfolio();
      pushToast('ok', 'Portfolio selected for the current account.');
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Portfolio selection failed'); }
    finally { setBusyAction(null); }
  };

  const handlePortfolioCreate = async (name: string, type: string) => {
    setBusyAction('portfolio-create');
    try {
      const created = await api.post<Portfolio>('/api/v1/portfolios', { name, type: type === 'Real' ? 1 : 0 });
      setSelectedPortfolioId(created.portfolioId);
      invalidatePortfolio();
      pushToast('ok', `Created portfolio ${created.name}.`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Portfolio creation failed'); }
    finally { setBusyAction(null); }
  };

  const handlePortfolioCashMovement = async (kind: 'deposit' | 'withdraw', amountInr: number, notes: string) => {
    if (!selectedPortfolioId) return;
    setBusyAction(`portfolio-${kind}`);
    try {
      await api.post(`/api/v1/portfolios/${selectedPortfolioId}/${kind}`, { amountInr, notes: notes || null });
      invalidatePortfolio();
      pushToast('ok', `${kind === 'deposit' ? 'Deposit' : 'Withdrawal'} recorded in the audit ledger.`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : `${kind} failed`); }
    finally { setBusyAction(null); }
  };

  const handlePortfolioRiskLimit = async (maxRiskInr: number) => {
    if (!selectedPortfolioId) return;
    setBusyAction('portfolio-risk');
    try {
      await api.put(`/api/v1/portfolios/${selectedPortfolioId}/risk-limit`, { maxRiskInr });
      invalidatePortfolio();
      pushToast('ok', 'Portfolio risk cap updated.');
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Risk cap update failed'); }
    finally { setBusyAction(null); }
  };

  const authQuery = useQuery({
    queryKey: ['auth'],
    queryFn: () => api.get<AuthStatus>('/api/v1/auth/status'),
    staleTime: 60_000,
  });

  const canRead = !authQuery.data || !authQuery.data.requireAuthForReads || authQuery.data.authenticated;

  const portfoliosQuery = useQuery({
    queryKey: ['portfolios'],
    queryFn: () => api.get<{ items: Portfolio[] }>('/api/v1/portfolios'),
    enabled: canRead && tab === 'portfolio',
  });

  useEffect(() => {
    const first = portfoliosQuery.data?.items[0]?.portfolioId;
    if (first && (!selectedPortfolioId || !portfoliosQuery.data?.items.some((p) => p.portfolioId === selectedPortfolioId))) {
      setSelectedPortfolioId(first);
    }
  }, [portfoliosQuery.data, selectedPortfolioId]);

  const portfolioSummaryQuery = useQuery({
    queryKey: ['portfolio-summary', selectedPortfolioId],
    queryFn: () => api.get<PortfolioSummary>(`/api/v1/portfolios/${selectedPortfolioId}/summary`),
    enabled: canRead && tab === 'portfolio' && selectedPortfolioId !== null,
  });
  const portfolioLedgerQuery = useQuery({
    queryKey: ['portfolio-ledger', selectedPortfolioId],
    queryFn: () => api.get<{ items: PortfolioLedgerEntry[] }>(`/api/v1/portfolios/${selectedPortfolioId}/ledger?limit=100`),
    enabled: canRead && tab === 'portfolio' && selectedPortfolioId !== null,
  });
  const portfolioPositionsQuery = useQuery({
    queryKey: ['portfolio-positions', selectedPortfolioId],
    queryFn: () => api.get<{ items: PortfolioPositionItem[] }>(`/api/v1/portfolios/${selectedPortfolioId}/positions?limit=100`),
    enabled: canRead && tab === 'portfolio' && selectedPortfolioId !== null,
  });
  const portfolioOrdersQuery = useQuery({
    queryKey: ['portfolio-orders', selectedPortfolioId],
    queryFn: () => api.get<{ items: OrderAuditItem[] }>(`/api/v1/portfolios/${selectedPortfolioId}/orders?limit=100`),
    enabled: canRead && tab === 'portfolio' && selectedPortfolioId !== null,
  });

  // Existing TradingAgent queries (unchanged)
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

  const versionQuery = useQuery({
    queryKey: ['version'],
    queryFn: () => api.get<SystemVersionResponse>('/api/v1/version'),
    enabled: canRead,
    staleTime: 60_000,
  });

  const positionsQuery = useQuery({
    queryKey: ['positions'],
    queryFn: () => api.get<PositionsResponse>('/api/v1/positions?limit=100'),
    enabled: canRead,
    refetchInterval: tab === 'positions' ? 2_000 : tab === 'overview' ? 5_000 : 15_000,
    refetchIntervalInBackground: false,
  });

  const proposalsQuery = useQuery({
    queryKey: ['proposals'],
    queryFn: () => api.get<ProposalsResponse>('/api/v1/proposals?limit=50'),
    enabled: canRead,
    refetchInterval: tab === 'proposals' || tab === 'overview' ? 3_000 : 15_000,
  });

  const candlesQuery = useQuery({
    queryKey: ['candles', marketSymbol, timeframe],
    queryFn: () =>
      api.get<CandlesResponse>(
        `/api/v1/candles?symbol=${encodeURIComponent(marketSymbol)}&timeframe=${timeframe}&limit=160`
      ),
    enabled: canRead && tab === 'market',
    refetchInterval: 10_000,
  });

  const optionChainQuery = useQuery({
    queryKey: ['option-chain', marketSymbol],
    queryFn: () =>
      api.get<OptionChainResponse>(`/api/v1/option-chain?symbol=${encodeURIComponent(marketSymbol)}`),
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
    queryFn: () => api.get<SignalsResponse>('/api/v1/signals?limit=250'),
    enabled: canRead && tab === 'orders',
    refetchInterval: 10_000,
  });

  const performanceQuery = useQuery({
    queryKey: ['performance', perfStrategy, perfMode],
    queryFn: () => {
      const qs = new URLSearchParams({ limit: '1000', strategy: perfStrategy, mode: perfMode });
      return api.get<PerformanceResponse>(`/api/v1/performance?${qs.toString()}`);
    },
    enabled: canRead && tab === 'performance',
    refetchInterval: 15_000,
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

  // New Universal Market Intelligence queries
  const indicesQuery = useQuery({
    queryKey: ['ume-indices'],
    queryFn: () => api.get<MarketIndicesResponse>('/api/v1/market/indices'),
    enabled: canRead && tab === 'ume-market',
    refetchInterval: 10_000,
  });

  const breadthQuery = useQuery({
    queryKey: ['ume-breadth'],
    queryFn: () => api.get<BreadthResponse>('/api/v1/market/breadth'),
    enabled: canRead && tab === 'ume-market',
    refetchInterval: 30_000,
  });

  const oiMoversQuery = useQuery({
    queryKey: ['ume-oi-movers'],
    queryFn: () => api.get<{ items: OiMoverItem[]; note?: string; generatedAtUtc: string }>('/api/v1/options/oi-movers'),
    enabled: canRead && tab === 'ume-market',
    refetchInterval: 30_000,
  });

  const symAnalyticsQuery = useQuery({
    queryKey: ['ume-sym-analytics'],
    queryFn: () => api.get<any>('/api/v1/market/candles/NIFTY?interval=5m&days=3'),
    enabled: canRead && tab === 'ume-market',
    refetchInterval: 30_000,
  });

  const marketMapQuery = useQuery({
    queryKey: ['ume-market-map', marketMapBasket],
    queryFn: () => api.get<MarketMapResponse>(`/api/v1/market/map?basket=${encodeURIComponent(marketMapBasket)}`),
    enabled: canRead && tab === 'ume-market-map',
    refetchInterval: 2_000,
  });

  const scannersQuery = useQuery({
    queryKey: ['ume-scanners'],
    queryFn: () => api.get<{ scanners: ScannerSummaryItem[]; generatedAtUtc: string }>('/api/v1/scanners'),
    enabled: canRead && (tab === 'ume-scanners' || tab === 'ume-admin'),
    refetchInterval: 15_000,
  });

  const strategiesQuery = useQuery({
    queryKey: ['strategies'],
    queryFn: () => api.get<{ strategies: StrategyDescriptorItem[]; generatedAtUtc: string }>('/api/v1/strategies'),
    enabled: canRead && tab === 'ume-scanners',
    refetchInterval: 15_000,
  });

  const newsQuery = useQuery({
    queryKey: ['ume-news'],
    queryFn: () => api.get<{ items: NewsItem[]; count: number; generatedAtUtc: string }>('/api/v1/news/latest?limit=60'),
    enabled: canRead && tab === 'ume-intel',
    refetchInterval: 60_000,
  });

  const sentimentQuery = useQuery({
    queryKey: ['ume-sentiment'],
    queryFn: () => api.get<any>('/api/v1/news/sentiment'),
    enabled: canRead && tab === 'ume-intel',
    refetchInterval: 60_000,
  });

  const sectorImpactQuery = useQuery({
    queryKey: ['ume-sector-impact'],
    queryFn: () => api.get<{ sectors: any[]; generatedAtUtc: string }>('/api/v1/news/sector-impact'),
    enabled: canRead && tab === 'ume-intel',
    refetchInterval: 60_000,
  });

  const macroQuery = useQuery({
    queryKey: ['ume-macro'],
    queryFn: () => api.get<{ available: boolean; snapshot: MacroSnapshot | null; generatedAtUtc: string }>('/api/v1/macro/snapshot'),
    enabled: canRead && tab === 'ume-intel',
    refetchInterval: 60_000,
  });

  const fiiDiiQuery = useQuery({
    queryKey: ['ume-fiidii'],
    queryFn: () => api.get<any>('/api/v1/flows/fii-dii'),
    enabled: canRead && tab === 'ume-intel',
    refetchInterval: 120_000,
  });

  const watchlistsQuery = useQuery({
    queryKey: ['ume-watchlists'],
    queryFn: () => api.get<{ items: WatchlistDto[]; generatedAtUtc: string }>('/api/v1/watchlists'),
    enabled: canRead && (tab === 'ume-watchlists' || tab === 'ume-scanners'),
    refetchInterval: 30_000,
  });

  const watchlistPerfQuery = useQuery({
    queryKey: ['ume-wl-perf'],
    queryFn: () => api.get<{ items: WatchlistItemDto[]; byScanner: any[]; totalTracked: number; generatedAtUtc: string }>('/api/v1/watchlists/performance'),
    enabled: canRead && tab === 'ume-watchlists',
    refetchInterval: 30_000,
  });

  const backtestsQuery = useQuery({
    queryKey: ['ume-backtests'],
    queryFn: () => api.get<{ runs: BacktestRunSummary[]; generatedAtUtc: string }>('/api/v1/backtests'),
    enabled: canRead && tab === 'ume-watchlists',
    refetchInterval: 60_000,
  });

  const providersQuery = useQuery({
    queryKey: ['ume-providers'],
    queryFn: () => api.get<{ providers: ProviderRegistryEntry[]; generatedAtUtc: string }>('/api/v1/admin/providers'),
    enabled: canRead && tab === 'ume-admin',
    refetchInterval: 30_000,
  });

  // Existing SSE live overview stream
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
      } catch { /* ignore */ }
    });
    es.onerror = () => { if (!closed) setSseState('fallback'); };
    return () => { closed = true; es.close(); };
  }, [canRead]);

  // New SignalR MarketHub connection for real-time scanner/news/provider events
  useEffect(() => {
    if (!canRead) return;
    let stopped = false;
    const conn = new HubConnectionBuilder()
      .withUrl('/hubs/market', { withCredentials: true })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build();

    conn.on('ScannerCompleted', (payload: { scannerId?: string; status?: string; candidatesFound?: number }) => {
      queryClient.invalidateQueries({ queryKey: ['ume-scanners'] });
      if (payload.scannerId) {
        pushToast('ok', `Scanner ${payload.scannerId}: ${payload.status} (${payload.candidatesFound ?? 0} found)`);
      }
    });
    conn.on('NewsEventReceived', () => {
      queryClient.invalidateQueries({ queryKey: ['ume-news'] });
      queryClient.invalidateQueries({ queryKey: ['ume-sentiment'] });
      queryClient.invalidateQueries({ queryKey: ['ume-sector-impact'] });
    });
    conn.on('ProviderHealthChanged', () => {
      queryClient.invalidateQueries({ queryKey: ['ume-providers'] });
    });
    conn.on('PositionChanged', (payload: { action?: string }) => {
      queryClient.invalidateQueries({ queryKey: ['positions'] });
      queryClient.invalidateQueries({ queryKey: ['overview'] });
      if (payload?.action !== 'tick') {
        queryClient.invalidateQueries({ queryKey: ['performance'] });
        queryClient.invalidateQueries({ queryKey: ['orders'] });
        queryClient.invalidateQueries({ queryKey: ['proposals'] });
      }
    });
    conn.on('ProposalChanged', () => {
      queryClient.invalidateQueries({ queryKey: ['proposals'] });
      queryClient.invalidateQueries({ queryKey: ['overview'] });
    });
    conn.on('QuoteUpdated', (payload: { securityId?: string; ltp?: number; utc?: string }) => {
      if (payload?.securityId && typeof payload.ltp === 'number' && payload.ltp > 0) {
        setLiveQuotes((prev) => ({
          ...prev,
          [payload.securityId!]: { ltp: payload.ltp!, utc: payload.utc ?? new Date().toISOString() },
        }));
      }
    });

    conn.start()
      .then(() => {
        if (!stopped) {
          setHubState('live');
          return conn.invoke('SubscribeAll');
        }
      })
      .catch(() => { if (!stopped) setHubState('off'); });

    return () => {
      stopped = true;
      conn.stop().catch(() => {});
    };
  }, [canRead, queryClient]);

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
    pushToast('ok', 'All trading & market intelligence data refreshed.');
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

  // Existing action handlers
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
    } finally { setBusyAction(null); }
  };

  const handleRefreshHealth = async () => {
    setBusyAction('health');
    try {
      const fresh = await api.get<HealthResponse>('/api/v1/health?refresh=true');
      queryClient.setQueryData(['health'], fresh);
      pushToast('ok', `Health re-checked: ${fresh.status.toUpperCase()}`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Health refresh failed'); }
    finally { setBusyAction(null); }
  };

  const handleRefreshFunds = async () => {
    setBusyAction('funds');
    try {
      const fresh = await api.get<FundsResponse>('/api/v1/funds?refresh=true');
      queryClient.setQueryData(['funds'], fresh);
      pushToast(fresh.available ? 'ok' : 'err', fresh.available ? 'DhanHQ funds refreshed.' : (fresh.message ?? 'Funds unavailable.'));
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Funds refresh failed'); }
    finally { setBusyAction(null); }
  };

  const handleDecision = async (proposalId: string, action: 'approve' | 'half' | 'reject') => {
    setBusyProposalId(proposalId);
    try {
      const res = await api.post<{ status: string }>(`/api/v1/proposals/${proposalId}/decision`, { action });
      pushToast('ok', `Proposal ${action.toUpperCase()} → ${res.status ?? 'updated'}`);
      queryClient.invalidateQueries({ queryKey: ['proposals'] });
      queryClient.invalidateQueries({ queryKey: ['positions'] });
      queryClient.invalidateQueries({ queryKey: ['overview'] });
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Decision failed'); }
    finally { setBusyProposalId(null); }
  };

  const executeSquareOff = async () => {
    setConfirmModal(null);
    setBusyAction('squareoff');
    try {
      const res = await api.post<{ squaredOffCount: number }>('/api/v1/positions/squareoff');
      pushToast('ok', `Manual square-off completed for ${res.squaredOffCount} position(s).`);
      queryClient.invalidateQueries({ queryKey: ['positions'] });
      queryClient.invalidateQueries({ queryKey: ['overview'] });
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Square-off failed'); }
    finally { setBusyAction(null); }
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
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Kill switch failed'); }
    finally { setBusyAction(null); }
  };

  const handleResume = async () => {
    setBusyAction('resume');
    try {
      await api.post('/api/v1/system/resume');
      pushToast('ok', 'System resumed — halt flag cleared.');
      queryClient.invalidateQueries({ queryKey: ['overview'] });
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Resume failed'); }
    finally { setBusyAction(null); }
  };

  // New Universal Market Engine action handlers
  const handleRunScanner = async (scannerId: string) => {
    setRunningScannerId(scannerId);
    try {
      const res = await api.post<{ run: ScannerRunRecord }>(`/api/v1/scanners/${scannerId}/runs`);
      setSelectedRun(res.run);
      queryClient.invalidateQueries({ queryKey: ['ume-scanners'] });
      queryClient.invalidateQueries({ queryKey: ['ume-breadth'] });
      pushToast('ok', `Ran ${scannerId}: ${res.run.candidatesFound} candidate(s).`);
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Scanner run failed');
    } finally { setRunningScannerId(null); }
  };

  const handleInspectRun = async (runId: string) => {
    try {
      const res = await api.get<{ run: ScannerRunRecord }>(`/api/v1/scanner-runs/${runId}`);
      setSelectedRun(res.run);
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Failed loading run details');
    }
  };

  const handleTakeScannerCall = async (candidate: ScannerCandidateResult, scannerId: string, forceApproval = false) => {
    setBusyAction(`take-${candidate.candidateId}`);
    try {
      const res = await api.post<{ result: { succeeded: boolean; action: string; proposalId?: string; message: string } }>(
        `/api/v1/scanner-candidates/${candidate.candidateId}/trade`,
        { scannerId, forceApproval }
      );
      queryClient.invalidateQueries({ queryKey: ['proposals'] });
      queryClient.invalidateQueries({ queryKey: ['positions'] });
      queryClient.invalidateQueries({ queryKey: ['overview'] });
      pushToast(res.result.succeeded ? 'ok' : 'err', res.result.message);
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Failed to take call on candidate');
    } finally {
      setBusyAction(null);
    }
  };

  const handleToggleScanner = async (scannerId: string, enabled: boolean) => {
    try {
      const res = await fetch(`/api/v1/admin/scanner-configurations/${scannerId}`, {
        method: 'PUT',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ enabled }),
      });
      if (!res.ok) throw new Error(`${res.status} ${res.statusText}`);
      queryClient.invalidateQueries({ queryKey: ['ume-scanners'] });
      pushToast('ok', `${scannerId} ${enabled ? 'enabled' : 'disabled'}.`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Update failed'); }
  };

  const handleToggleStrategy = async (strategyId: string, enabled: boolean) => {
    try {
      await api.post(`/api/v1/strategies/${encodeURIComponent(strategyId)}/toggle`, { enabled });
      queryClient.invalidateQueries({ queryKey: ['strategies'] });
      pushToast('ok', `Strategy ${strategyId} ${enabled ? 'enabled' : 'disabled'}.`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Strategy toggle failed'); }
  };

  const handleRefreshNews = async () => {
    setBusyAction('news');
    try {
      const res = await api.post<{ ingestedCount: number }>('/api/v1/news/refresh');
      queryClient.invalidateQueries({ queryKey: ['ume-news'] });
      queryClient.invalidateQueries({ queryKey: ['ume-sentiment'] });
      queryClient.invalidateQueries({ queryKey: ['ume-sector-impact'] });
      pushToast('ok', `News poll complete (${res.ingestedCount} items fetched).`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'News poll failed'); }
    finally { setBusyAction(null); }
  };

  const handleRefreshMacro = async () => {
    setBusyAction('macro');
    try {
      const res = await api.post<{ available: boolean }>('/api/v1/macro/refresh');
      queryClient.invalidateQueries({ queryKey: ['ume-macro'] });
      pushToast(res.available ? 'ok' : 'err', res.available ? 'Macro snapshot updated.' : 'Macro feed unavailable.');
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Macro refresh failed'); }
    finally { setBusyAction(null); }
  };

  const handleCreateWatchlist = async (name: string, description: string) => {
    try {
      await api.post('/api/v1/watchlists', { name, description });
      queryClient.invalidateQueries({ queryKey: ['ume-watchlists'] });
      pushToast('ok', `Created watchlist "${name}".`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Create failed'); }
  };

  const handleAddToWatchlist = async (watchlistId: string, c: ScannerCandidateResult, scannerId: string) => {
    try {
      await api.post(`/api/v1/watchlists/${watchlistId}/items`, {
        symbol: c.symbol,
        scannerId,
        direction: c.direction,
        referencePrice: c.referencePrice,
        stopLoss: c.stopLoss,
        target1: c.target1,
        score: c.score.combinedScore,
        provider: c.provider,
      });
      queryClient.invalidateQueries({ queryKey: ['ume-wl-perf'] });
      queryClient.invalidateQueries({ queryKey: ['ume-watchlists'] });
      pushToast('ok', `Added ${c.symbol} to watchlist.`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Add failed'); }
  };

  const handleDeleteWatchlistItem = async (watchlistId: string, itemId: string) => {
    try {
      await fetch(`/api/v1/watchlists/${watchlistId}/items/${itemId}`, { method: 'DELETE', credentials: 'include' });
      queryClient.invalidateQueries({ queryKey: ['ume-wl-perf'] });
      queryClient.invalidateQueries({ queryKey: ['ume-watchlists'] });
      pushToast('ok', 'Removed watchlist item.');
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Delete failed'); }
  };

  const handleRunBacktest = async (scannerId: string, symbol: string, lookbackDays: number) => {
    setRunningBacktest(true);
    try {
      const res = await api.post<BacktestRunResult>('/api/v1/backtests/run', { scannerId, symbol, lookbackDays });
      if (res.succeeded) {
        setLastBacktest(res);
        queryClient.invalidateQueries({ queryKey: ['ume-backtests'] });
        pushToast('ok', `Backtest completed for ${symbol} (${scannerId} · ${res.interval ?? '1d'} · ${res.trades?.length ?? 0} trades).`);
      } else {
        pushToast('err', res.error ?? 'Backtest failed (insufficient real data).');
      }
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Backtest failed'); }
    finally { setRunningBacktest(false); }
  };

  const handleRiskCheck = async (entryPremium: number, stopPoints: number, lots: number): Promise<RiskAssessment | null> => {
    try {
      const res = await api.post<{ assessment: RiskAssessment }>('/api/v1/options/risk-check', { entryPremium, stopPoints, lots });
      return res.assessment;
    } catch (err) {
      pushToast('err', err instanceof Error ? err.message : 'Risk check failed');
      return null;
    }
  };

  const handleRefreshAllProviders = async () => {
    setBusyAction('providers');
    try {
      const fresh = await api.get<{ providers: ProviderRegistryEntry[]; generatedAtUtc: string }>('/api/v1/admin/providers/health');
      queryClient.setQueryData(['ume-providers'], fresh);
      pushToast('ok', 'Provider health refreshed.');
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Refresh failed'); }
    finally { setBusyAction(null); }
  };

  const handleTestProvider = async (providerId: string) => {
    setBusyAction('providers');
    try {
      await api.post(`/api/v1/admin/providers/${providerId}/test`);
      queryClient.invalidateQueries({ queryKey: ['ume-providers'] });
      pushToast('ok', `Tested provider ${providerId}.`);
    } catch (err) { pushToast('err', err instanceof Error ? err.message : 'Test failed'); }
    finally { setBusyAction(null); }
  };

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
            <div className="brand-sub">Trading + Market Intel</div>
          </div>
        </div>

        <div className="nav-section-label">Trading Agent</div>
        <nav className="nav-list">
          {TRADING_NAV.map((item) => (
            <button
              key={item.id}
              className={`nav-btn ${tab === item.id ? 'active' : ''}`}
              onClick={() => { setTab(item.id); setSidebarOpen(false); }}
            >
              {item.icon}
              <span>{item.label}</span>
              {item.id === 'proposals' && pendingBadge > 0 && <span className="nav-badge">{pendingBadge}</span>}
              {item.id === 'positions' && openPosBadge > 0 && <span className="nav-badge green">{openPosBadge}</span>}
            </button>
          ))}
        </nav>

        <div className="nav-section-label">Market Intelligence</div>
        <nav className="nav-list">
          {UME_NAV.map((item) => (
            <button
              key={item.id}
              className={`nav-btn ${tab === item.id ? 'active' : ''}`}
              onClick={() => { setTab(item.id); setSidebarOpen(false); }}
            >
              {item.icon}
              <span>{item.label}</span>
            </button>
          ))}
        </nav>

        <div className="sidebar-footer">
          <div className="stream-indicator">
            <span className={`pulse-dot ${sseState === 'live' ? 'live' : sseState === 'fallback' ? 'warn' : ''}`} />
            <span>SSE: {sseState}</span>
            <span style={{ marginLeft: 'auto', opacity: 0.7 }}>Hub: {hubState}</span>
          </div>
          {overview && (
            <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
              <span className={`badge ${overview.executionMode === 'LIVE' ? 'red' : 'blue'}`}>{overview.executionMode}</span>
              <span className={`badge ${overview.isSystemHalted ? 'red' : 'green'}`}>
                {overview.isSystemHalted ? 'HALTED' : 'ACTIVE'}
              </span>
            </div>
          )}
          <button
            type="button"
            onClick={() => { setTab('health'); setSidebarOpen(false); }}
            title="View all service versions & build details"
            style={{
              display: 'flex',
              justifyContent: 'space-between',
              alignItems: 'center',
              gap: 6,
              width: '100%',
              padding: '5px 8px',
              borderRadius: 6,
              border: '1px solid var(--border-subtle)',
              background: 'var(--bg-subtle)',
              color: 'var(--text-secondary)',
              fontSize: 11,
              cursor: 'pointer',
            }}
          >
            <span className="mono">UI v{__APP_VERSION__}</span>
            <span className="mono">API {versionQuery.data ? `v${versionQuery.data.version}` : '…'}</span>
          </button>
          {authQuery.data?.authRequired && authQuery.data.authenticated && (
            <button className="btn btn-sm" onClick={handleLogout}><LogOut size={12} /> Sign Out</button>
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
              pendingProposals={(proposalsQuery.data?.items ?? []).filter((p) => p.isActionable && new Date(p.expiresAtUtc).getTime() > nowMs)}
              busyProposalId={busyProposalId}
              nowMs={nowMs}
              busyAction={busyAction}
              onSync={handleSync}
              onRefreshHealth={handleRefreshHealth}
              onSquareOff={() => setConfirmModal('squareoff')}
              onKill={() => setConfirmModal('kill')}
              onResume={handleResume}
              onDecision={handleDecision}
              onNavigate={(next) => setTab(next as TabId)}
            />
          )}

          {tab === 'overview' && !overview && !overviewQuery.isError && (
            <div className="card empty-state" style={{ padding: 48 }}>
              <Activity size={28} className="muted" />
              <span>Connecting to AgentMark live telemetry…</span>
            </div>
          )}

          {tab === 'portfolio' && (
            <PortfolioPage
              portfolios={portfoliosQuery.data?.items ?? []}
              selectedId={selectedPortfolioId}
              summary={portfolioSummaryQuery.data}
              ledger={portfolioLedgerQuery.data?.items ?? []}
              positions={portfolioPositionsQuery.data?.items ?? []}
              orders={portfolioOrdersQuery.data?.items ?? []}
              busyAction={busyAction}
              onSelect={handlePortfolioSelect}
              onCreate={handlePortfolioCreate}
              onCashMovement={handlePortfolioCashMovement}
              onRiskLimit={handlePortfolioRiskLimit}
            />
          )}

          {tab === 'proposals' && (
            <ProposalsPage
              data={proposalsQuery.data}
              overview={overview}
              nowMs={nowMs}
              busyProposalId={busyProposalId}
              onDecision={handleDecision}
              onNavigate={(next) => setTab(next as TabId)}
              onSync={handleSync}
            />
          )}

          {tab === 'positions' && (
            <PositionsPage
              data={positionsQuery.data}
              overview={overview}
              nowMs={nowMs}
              busyAction={busyAction}
              onSquareOff={() => setConfirmModal('squareoff')}
              onSquareOffPosition={(positionId) => setConfirmModal({ type: 'position', positionId })}
               onUpdateProtection={updatePositionProtection}
              onNavigate={(next) => setTab(next as TabId)}
            />
          )}

      {typeof confirmModal === 'object' && confirmModal !== null && confirmModal.type === 'position' && (
        <div className="modal-backdrop">
          <div className="modal">
            <h3>Confirm Position Square-Off</h3>
            <p>This immediately exits the selected position at market price. The system will remain active.</p>
            <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8 }}>
              <button className="btn" onClick={() => setConfirmModal(null)}>Cancel</button>
              <button className="btn btn-amber" onClick={() => executePositionSquareOff(confirmModal.positionId)}>Confirm Square Off</button>
            </div>
          </div>
        </div>
      )}

          {tab === 'performance' && (
            <PerformancePage
              data={performanceQuery.data}
              nowMs={nowMs}
              strategyFilter={perfStrategy}
              modeFilter={perfMode}
              onStrategyFilterChange={setPerfStrategy}
              onModeFilterChange={setPerfMode}
            />
          )}

          {tab === 'market' && (
            <MarketDataPage
              candles={candlesQuery.data}
              optionChain={optionChainQuery.data}
              symbol={marketSymbol}
              onSymbolChange={setMarketSymbol}
              timeframe={timeframe}
              onTimeframeChange={setTimeframe}
              nowMs={nowMs}
              onSync={handleSync}
              busyAction={busyAction}
              error={candlesQuery.error ?? optionChainQuery.error}
            />
          )}

          {tab === 'orders' && <OrdersSignalsPage orders={ordersQuery.data} signals={signalsQuery.data} nowMs={nowMs} />}

          {tab === 'health' && (
            <HealthConfigPage
              health={healthQuery.data}
              funds={fundsQuery.data}
              config={configQuery.data}
              versionInfo={versionQuery.data}
              nowMs={nowMs}
              busyAction={busyAction}
              onRefreshHealth={handleRefreshHealth}
              onRefreshFunds={handleRefreshFunds}
            />
          )}

          {tab === 'ume-market' && (
            <MarketHubPage
              indices={indicesQuery.data}
              breadth={breadthQuery.data}
              oiMovers={oiMoversQuery.data}
              symbolAnalytics={symAnalyticsQuery.data}
              queryErrors={[
                indicesQuery.error ? { source: 'Indices (/api/v1/market/indices)', error: indicesQuery.error } : null,
                breadthQuery.error ? { source: 'Breadth (/api/v1/market/breadth)', error: breadthQuery.error } : null,
                oiMoversQuery.error ? { source: 'OI Movers (/api/v1/options/oi-movers)', error: oiMoversQuery.error } : null,
                symAnalyticsQuery.error ? { source: 'Candles & SMC (/api/v1/market/candles/NIFTY)', error: symAnalyticsQuery.error } : null,
              ].filter((x): x is { source: string; error: Error } => x !== null)}
              nowMs={nowMs}
            />
          )}

          {tab === 'ume-market-map' && (
            <MarketMapPage
              data={marketMapQuery.data}
              error={marketMapQuery.error}
              liveQuotes={liveQuotes}
              selectedBasket={marketMapBasket}
              onSelectBasket={setMarketMapBasket}
              onRefresh={() => marketMapQuery.refetch()}
              onToast={pushToast}
              isFetching={marketMapQuery.isFetching}
              nowMs={nowMs}
            />
          )}

          {tab === 'ume-nse-mcp' && (
            <NseMcpPage nowMs={nowMs} onToast={pushToast} />
          )}

          {tab === 'ume-scanners' && (
            <ScannersPage
              scanners={scannersQuery.data?.scanners ?? []}
              strategies={strategiesQuery.data?.strategies ?? []}
              watchlists={watchlistsQuery.data?.items ?? []}
              lastRun={selectedRun}
              nowMs={nowMs}
              runningScannerId={runningScannerId}
              takingCandidateId={busyAction?.startsWith('take-') ? busyAction.slice(5) : null}
              onRunScanner={handleRunScanner}
              onToggleScanner={handleToggleScanner}
              onToggleStrategy={handleToggleStrategy}
              onInspectRun={handleInspectRun}
              onAddToWatchlist={handleAddToWatchlist}
              onTakeCall={handleTakeScannerCall}
              generatedAtUtc={scannersQuery.data?.generatedAtUtc}
            />
          )}

          {tab === 'ume-intel' && (
            <IntelligencePage
              news={newsQuery.data?.items ?? []}
              sentiment={sentimentQuery.data}
              sectorImpact={sectorImpactQuery.data?.sectors}
              macro={macroQuery.data}
              fiiDii={fiiDiiQuery.data}
              nowMs={nowMs}
              busyAction={busyAction}
              onRefreshNews={handleRefreshNews}
              onRefreshMacro={handleRefreshMacro}
            />
          )}

          {tab === 'ume-watchlists' && (
            <WatchlistsBacktestPage
              watchlists={watchlistsQuery.data?.items ?? []}
              perfItems={watchlistPerfQuery.data?.items ?? []}
              byScanner={watchlistPerfQuery.data?.byScanner ?? []}
              backtests={backtestsQuery.data?.runs ?? []}
              lastBacktest={lastBacktest}
              runningBacktest={runningBacktest}
              nowMs={nowMs}
              onCreateWatchlist={handleCreateWatchlist}
              onDeleteItem={handleDeleteWatchlistItem}
              onRunBacktest={handleRunBacktest}
              onRiskCheck={handleRiskCheck}
            />
          )}

          {tab === 'ume-admin' && (
            <ProvidersAdminPage
              providers={providersQuery.data?.providers ?? []}
              scanners={scannersQuery.data?.scanners ?? []}
              nowMs={nowMs}
              busyAction={busyAction}
              onRefreshAllProviders={handleRefreshAllProviders}
              onTestProvider={handleTestProvider}
              onToggleScanner={handleToggleScanner}
              generatedAtUtc={providersQuery.data?.generatedAtUtc}
            />
          )}
        </main>
      </div>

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
            <input className="input" placeholder="Optional reason" value={killReason} onChange={(e) => setKillReason(e.target.value)} />
            <input className="input" placeholder="Type KILL to confirm" value={killConfirmText} onChange={(e) => setKillConfirmText(e.target.value)} autoFocus />
            <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8 }}>
              <button className="btn" onClick={() => { setConfirmModal(null); setKillConfirmText(''); }}>Cancel</button>
              <button className="btn btn-danger-solid" disabled={killConfirmText.trim().toUpperCase() !== 'KILL'} onClick={executeKill}>
                Activate Kill Switch
              </button>
            </div>
          </div>
        </div>
      )}

      <div className="toast-stack">
        {toasts.map((t) => (
          <div key={t.id} className={`toast ${t.kind}`}>{t.text}</div>
        ))}
      </div>
    </div>
  );
}

export default App;
