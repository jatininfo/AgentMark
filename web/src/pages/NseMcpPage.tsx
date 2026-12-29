import React, { useState } from 'react';
import { Activity, Database, RefreshCw, Search, TrendingDown, TrendingUp, Wrench } from 'lucide-react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import { formatCompactNumber, formatPrice } from '../lib/format';
import { ExpandableCard } from '../components/ExpandableCard';
import { TimestampBadge } from '../components/Infographics';

interface NseMcpServerStatus {
  serverKey: string;
  endpoint: string;
  enabled: boolean;
  healthy: boolean;
  toolCount: number;
  latencyMs: number | null;
  error: string | null;
  checkedAtUtc: string;
}

interface NseMcpStatusResponse {
  enabled: boolean;
  healthy: boolean;
  bhavcopy: NseMcpServerStatus;
  marketLive: NseMcpServerStatus;
  disclaimer: string;
  generatedAtUtc: string;
}

interface NseMcpToolInfo {
  server: string;
  name: string;
  description: string;
  inputSchema: unknown;
}

interface NseMcpQuote {
  symbol: string;
  lastTradedPrice: number;
  open: number;
  high: number;
  low: number;
  previousClose: number;
  changePct: number;
  volume: number | null;
  turnover: number | null;
  exchangeTimestampUtc: string;
  provider: string;
}

interface NseMcpCandle {
  startTimeUtc: string;
  open: number;
  high: number;
  low: number;
  close: number;
  volume: number;
  provider: string;
}

interface NseMcpBreadthResponse {
  available: boolean;
  saved: boolean;
  breadth?: {
    sessionDateIst: string;
    universe: string;
    advancers: number;
    decliners: number;
    unchanged: number;
    advanceDeclineRatio: number;
    totalEvaluated: number;
    provider: string;
  } | null;
  generatedAtUtc: string;
}

interface Props {
  nowMs: number;
  onToast: (kind: 'ok' | 'err', text: string) => void;
}

export const NseMcpPage: React.FC<Props> = ({ nowMs, onToast }) => {
  const queryClient = useQueryClient();
  const [symbol, setSymbol] = useState('RELIANCE');
  const [submittedSymbol, setSubmittedSymbol] = useState('RELIANCE');
  const [days, setDays] = useState(90);
  const [moverSource, setMoverSource] = useState<'live' | 'bhavcopy'>('live');
  const [expandedTool, setExpandedTool] = useState<string | null>(null);
  const [syncingBreadth, setSyncingBreadth] = useState(false);

  const statusQuery = useQuery({
    queryKey: ['nse-mcp-status'],
    queryFn: () => api.get<NseMcpStatusResponse>('/api/v1/nse-mcp/status'),
    refetchInterval: 60_000,
  });

  const toolsQuery = useQuery({
    queryKey: ['nse-mcp-tools'],
    queryFn: () => api.get<{ count: number; tools: NseMcpToolInfo[]; generatedAtUtc: string }>('/api/v1/nse-mcp/tools?server=all'),
    staleTime: 300_000,
  });

  const moversQuery = useQuery({
    queryKey: ['nse-mcp-movers', moverSource],
    queryFn: () => api.get<{ source: string; gainers: NseMcpQuote[]; losers: NseMcpQuote[]; error?: string | null; generatedAtUtc: string }>(
      `/api/v1/nse-mcp/live/movers?source=${moverSource}&limit=10`,
    ),
    refetchInterval: moverSource === 'live' ? 60_000 : 300_000,
  });

  const historyQuery = useQuery({
    queryKey: ['nse-mcp-history', submittedSymbol, days],
    queryFn: () => api.get<{ symbol: string; count: number; unadjustedWarning: string; candles: NseMcpCandle[]; generatedAtUtc: string }>(
      `/api/v1/nse-mcp/bhavcopy/history/${encodeURIComponent(submittedSymbol)}?days=${days}`,
    ),
    enabled: submittedSymbol.length > 0,
  });

  const quoteQuery = useQuery({
    queryKey: ['nse-mcp-quote', submittedSymbol],
    queryFn: () => api.get<{ found: boolean; quote?: NseMcpQuote | null; note: string; generatedAtUtc: string }>(
      `/api/v1/nse-mcp/live/quote/${encodeURIComponent(submittedSymbol)}`,
    ),
    enabled: submittedSymbol.length > 0,
  });

  const corpQuery = useQuery({
    queryKey: ['nse-mcp-corp', submittedSymbol],
    queryFn: () => api.get<{ result: { succeeded: boolean; rawText?: string | null; error?: string | null } }>(
      `/api/v1/nse-mcp/bhavcopy/corporate-actions/${encodeURIComponent(submittedSymbol)}`,
    ),
    enabled: submittedSymbol.length > 0,
  });

  const w52Query = useQuery({
    queryKey: ['nse-mcp-52w', submittedSymbol],
    queryFn: () => api.get<{ result: { succeeded: boolean; rawText?: string | null; error?: string | null } }>(
      `/api/v1/nse-mcp/bhavcopy/52w/${encodeURIComponent(submittedSymbol)}`,
    ),
    enabled: submittedSymbol.length > 0,
  });

  const breadthQuery = useQuery({
    queryKey: ['nse-mcp-breadth'],
    queryFn: () => api.get<NseMcpBreadthResponse>('/api/v1/nse-mcp/bhavcopy/breadth'),
    staleTime: 120_000,
  });

  const handleSyncBreadth = async () => {
    setSyncingBreadth(true);
    try {
      const res = await api.get<NseMcpBreadthResponse>('/api/v1/nse-mcp/bhavcopy/breadth?save=true');
      if (res.saved && res.breadth) {
        queryClient.setQueryData(['nse-mcp-breadth'], res);
        queryClient.invalidateQueries({ queryKey: ['ume-breadth'] });
        onToast('ok', `Saved NSE Bhavcopy breadth (${res.breadth.advancers}A / ${res.breadth.decliners}D).`);
      } else {
        onToast('err', 'NSE Bhavcopy breadth unavailable right now.');
      }
    } catch (err) {
      onToast('err', err instanceof Error ? err.message : 'Breadth sync failed');
    } finally {
      setSyncingBreadth(false);
    }
  };

  const status = statusQuery.data;
  const bhav = status?.bhavcopy;
  const live = status?.marketLive;
  const breadth = breadthQuery.data?.breadth;

  const submitSearch = (e: React.FormEvent) => {
    e.preventDefault();
    const cleaned = symbol.trim().toUpperCase();
    if (cleaned) setSubmittedSymbol(cleaned);
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      <div className="banner warn" style={{ fontSize: 12 }}>
        <span>
          <strong>Official NSE MCP Data Notice:</strong> Free endpoints at <code className="mono">mcp.nseindia.in</code> provide EOD bhavcopy history (unadjusted for splits/bonuses) and 1–3 min delayed live snapshots. <strong>DhanHQ remains primary</strong> for real-time V-Squeeze execution, ticks & option chains.
        </span>
      </div>

      {/* Server Status Row */}
      <div className="grid-kpi">
        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">Bhavcopy MCP</span>
            <span className={`badge ${bhav?.healthy ? 'green' : bhav?.enabled ? 'red' : 'amber'}`}>
              {bhav?.healthy ? 'HEALTHY' : bhav?.enabled ? 'UNREACHABLE' : 'DISABLED'}
            </span>
          </div>
          <div className="kpi-value">{bhav?.toolCount ?? 0} <span style={{ fontSize: 13, fontWeight: 500, color: 'var(--text-muted)' }}>tools</span></div>
          <div className="kpi-meta">
            <span>{bhav?.latencyMs != null ? `${bhav.latencyMs}ms` : '—'}</span>
            <span className="mono" style={{ fontSize: 10.5 }}>/bhavcopy/cm/mcp</span>
          </div>
          {bhav?.error && <div className="neg" style={{ fontSize: 11 }}>{bhav.error}</div>}
        </div>

        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">CM Market Live MCP</span>
            <span className={`badge ${live?.healthy ? 'green' : live?.enabled ? 'red' : 'amber'}`}>
              {live?.healthy ? 'HEALTHY' : live?.enabled ? 'UNREACHABLE' : 'DISABLED'}
            </span>
          </div>
          <div className="kpi-value">{live?.toolCount ?? 0} <span style={{ fontSize: 13, fontWeight: 500, color: 'var(--text-muted)' }}>tools</span></div>
          <div className="kpi-meta">
            <span>{live?.latencyMs != null ? `${live.latencyMs}ms` : '—'}</span>
            <span className="mono" style={{ fontSize: 10.5 }}>/cmmkt/mcp</span>
          </div>
          {live?.error && <div className="neg" style={{ fontSize: 11 }}>{live.error}</div>}
        </div>

        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">Official EOD Breadth</span>
            <Activity size={14} className="info" />
          </div>
          <div className="kpi-value">
            {breadth ? `${breadth.advanceDeclineRatio.toFixed(2)}` : '—'}
          </div>
          <div className="kpi-meta">
            {breadth ? (
              <span><strong className="pos">{breadth.advancers}A</strong> / <strong className="neg">{breadth.decliners}D</strong> / {breadth.unchanged}U</span>
            ) : (
              <span>No breadth loaded yet</span>
            )}
            <button className="btn btn-sm btn-primary" disabled={syncingBreadth} onClick={handleSyncBreadth}>
              <Database size={11} /> {syncingBreadth ? 'Syncing…' : 'Save to DB'}
            </button>
          </div>
        </div>

        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">Quick Discovery</span>
            <Wrench size={14} className="warn" />
          </div>
          <div className="kpi-value">{toolsQuery.data?.count ?? 0}</div>
          <div className="kpi-meta">
            <span>Discovered tools</span>
            <button className="btn btn-sm" onClick={() => { statusQuery.refetch(); toolsQuery.refetch(); }}>
              <RefreshCw size={11} /> Refresh
            </button>
          </div>
        </div>
      </div>

      {/* Symbol Lookup: Delayed Quote + 52W + Corporate Actions */}
      <div className="card">
        <form onSubmit={submitSearch} style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
          <Search size={14} className="info" />
          <input
            className="input mono"
            style={{ width: 170 }}
            value={symbol}
            onChange={(e) => setSymbol(e.target.value.toUpperCase())}
            placeholder="NSE Symbol (e.g. RELIANCE)"
          />
          <select className="input" style={{ width: 130 }} value={days} onChange={(e) => setDays(Number(e.target.value))}>
            <option value={30}>30 Days</option>
            <option value={90}>90 Days</option>
            <option value={180}>180 Days</option>
            <option value={365}>365 Days</option>
          </select>
          <button type="submit" className="btn btn-primary btn-sm">Fetch Bhavcopy & Quote</button>
          <TimestampBadge utc={historyQuery.data?.generatedAtUtc} nowMs={nowMs} prefix="Fetched" />
        </form>

        {quoteQuery.data?.quote && (
          <div className="kv-grid" style={{ marginTop: 12 }}>
            <div className="kv-item">
              <div className="kv-key">{quoteQuery.data.quote.symbol} ({quoteQuery.data.quote.provider})</div>
              <div className="kv-val info">₹{formatPrice(quoteQuery.data.quote.lastTradedPrice)}</div>
            </div>
            <div className="kv-item">
              <div className="kv-key">Change %</div>
              <div className={`kv-val ${quoteQuery.data.quote.changePct >= 0 ? 'pos' : 'neg'}`}>
                {quoteQuery.data.quote.changePct >= 0 ? '+' : ''}{quoteQuery.data.quote.changePct.toFixed(2)}%
              </div>
            </div>
            <div className="kv-item">
              <div className="kv-key">O / H / L / Prev</div>
              <div className="kv-val" style={{ fontSize: 12 }}>
                {formatPrice(quoteQuery.data.quote.open)} / {formatPrice(quoteQuery.data.quote.high)} / {formatPrice(quoteQuery.data.quote.low)} / {formatPrice(quoteQuery.data.quote.previousClose)}
              </div>
            </div>
            <div className="kv-item">
              <div className="kv-key">Volume</div>
              <div className="kv-val">{quoteQuery.data.quote.volume != null ? formatCompactNumber(quoteQuery.data.quote.volume) : '—'}</div>
            </div>
          </div>
        )}
      </div>

      {/* Bhavcopy Historical EOD Table */}
      <ExpandableCard
        title={`Bhavcopy EOD History: ${submittedSymbol} (${historyQuery.data?.count ?? 0} sessions)`}
        subtitle={historyQuery.data?.unadjustedWarning ?? 'Daily OHLCV pulled from NSE official Bhavcopy MCP (chunked in 3-month windows)'}
        actions={<TimestampBadge utc={historyQuery.data?.generatedAtUtc} nowMs={nowMs} />}
      >
        {() =>
          historyQuery.isLoading ? (
            <div className="empty-state">Querying official NSE Bhavcopy MCP…</div>
          ) : !historyQuery.data?.candles.length ? (
            <div className="empty-state">No bhavcopy history returned for {submittedSymbol}. Upstream server may be unreachable or symbol invalid.</div>
          ) : (
            <div className="table-wrap" style={{ maxHeight: 380, overflowY: 'auto' }}>
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Date (IST)</th>
                    <th className="num">Open</th>
                    <th className="num">High</th>
                    <th className="num">Low</th>
                    <th className="num">Close</th>
                    <th className="num">Volume</th>
                    <th>Provider</th>
                  </tr>
                </thead>
                <tbody>
                  {[...historyQuery.data.candles].reverse().map((c) => (
                    <tr key={c.startTimeUtc}>
                      <td className="mono" style={{ color: 'var(--text-primary)' }}>{c.startTimeUtc.slice(0, 10)}</td>
                      <td className="num mono">₹{formatPrice(c.open)}</td>
                      <td className="num mono">₹{formatPrice(c.high)}</td>
                      <td className="num mono">₹{formatPrice(c.low)}</td>
                      <td className="num mono" style={{ fontWeight: 600 }}>₹{formatPrice(c.close)}</td>
                      <td className="num mono">{formatCompactNumber(c.volume)}</td>
                      <td><span className="badge blue">{c.provider}</span></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )
        }
      </ExpandableCard>

      {/* 52W High/Low + Corporate Actions */}
      <div className="grid-2">
        <div className="card">
          <div className="card-header">
            <div>
              <h2 className="card-title">52-Week High / Low ({submittedSymbol})</h2>
              <div className="card-subtitle">Raw MCP output (`get_52_week_high_low`)</div>
            </div>
          </div>
          {w52Query.data?.result?.succeeded && w52Query.data.result.rawText ? (
            <pre className="mono" style={{ fontSize: 11, maxHeight: 220, overflow: 'auto', margin: 0, whiteSpace: 'pre-wrap' }}>
              {w52Query.data.result.rawText}
            </pre>
          ) : (
            <div className="empty-state">{w52Query.data?.result?.error ?? 'No 52W data returned.'}</div>
          )}
        </div>

        <div className="card">
          <div className="card-header">
            <div>
              <h2 className="card-title">Corporate Actions ({submittedSymbol})</h2>
              <div className="card-subtitle">Splits, bonuses & dividends — cross-check unadjusted bhavcopy prices</div>
            </div>
          </div>
          {corpQuery.data?.result?.succeeded && corpQuery.data.result.rawText ? (
            <pre className="mono" style={{ fontSize: 11, maxHeight: 220, overflow: 'auto', margin: 0, whiteSpace: 'pre-wrap' }}>
              {corpQuery.data.result.rawText}
            </pre>
          ) : (
            <div className="empty-state">{corpQuery.data?.result?.error ?? 'No corporate actions returned.'}</div>
          )}
        </div>
      </div>

      {/* Market Movers */}
      <ExpandableCard
        title={<><TrendingUp size={14} className="pos" /> NSE MCP Top Gainers & Losers</>}
        subtitle={`Source: ${moverSource === 'live' ? 'CM Market Live (1–3 min delayed)' : 'Bhavcopy EOD'}`}
        actions={
          <div className="segmented">
            <button className={`seg-btn ${moverSource === 'live' ? 'active' : ''}`} onClick={() => setMoverSource('live')}>Live</button>
            <button className={`seg-btn ${moverSource === 'bhavcopy' ? 'active' : ''}`} onClick={() => setMoverSource('bhavcopy')}>Bhavcopy EOD</button>
          </div>
        }
      >
        {() =>
          moversQuery.data?.error ? (
            <div className="empty-state">{moversQuery.data.error}</div>
          ) : (
            <div className="grid-2">
              <div className="table-wrap">
                <div style={{ fontSize: 12, fontWeight: 600, marginBottom: 6 }} className="pos"><TrendingUp size={12} /> Top Gainers</div>
                <table className="data-table">
                  <thead><tr><th>Symbol</th><th className="num">LTP</th><th className="num">Chg %</th><th className="num">Vol</th></tr></thead>
                  <tbody>
                    {(moversQuery.data?.gainers ?? []).map((g) => (
                      <tr key={g.symbol}>
                        <td className="mono" style={{ color: 'var(--text-primary)' }}>{g.symbol}</td>
                        <td className="num mono">₹{formatPrice(g.lastTradedPrice)}</td>
                        <td className="num mono pos">+{g.changePct.toFixed(2)}%</td>
                        <td className="num mono">{g.volume != null ? formatCompactNumber(g.volume) : '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="table-wrap">
                <div style={{ fontSize: 12, fontWeight: 600, marginBottom: 6 }} className="neg"><TrendingDown size={12} /> Top Losers</div>
                <table className="data-table">
                  <thead><tr><th>Symbol</th><th className="num">LTP</th><th className="num">Chg %</th><th className="num">Vol</th></tr></thead>
                  <tbody>
                    {(moversQuery.data?.losers ?? []).map((l) => (
                      <tr key={l.symbol}>
                        <td className="mono" style={{ color: 'var(--text-primary)' }}>{l.symbol}</td>
                        <td className="num mono">₹{formatPrice(l.lastTradedPrice)}</td>
                        <td className="num mono neg">{l.changePct.toFixed(2)}%</td>
                        <td className="num mono">{l.volume != null ? formatCompactNumber(l.volume) : '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )
        }
      </ExpandableCard>

      {/* Discovered Tools */}
      <ExpandableCard
        title={<><Wrench size={14} className="info" /> Discovered NSE MCP Tools ({toolsQuery.data?.count ?? 0})</>}
        subtitle="Dynamically discovered via MCP tools/list — zero hardcoded tool schemas"
        actions={<TimestampBadge utc={toolsQuery.data?.generatedAtUtc} nowMs={nowMs} />}
      >
        {() =>
          !toolsQuery.data?.tools.length ? (
            <div className="empty-state">No tools discovered yet. Check connectivity to mcp.nseindia.in.</div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead><tr><th>Server</th><th>Tool Name</th><th>Description</th><th>Schema</th></tr></thead>
                <tbody>
                  {toolsQuery.data.tools.map((t) => {
                    const key = `${t.server}:${t.name}`;
                    const open = expandedTool === key;
                    return (
                      <React.Fragment key={key}>
                        <tr>
                          <td><span className={`badge ${t.server === 'bhavcopy' ? 'blue' : 'green'}`}>{t.server}</span></td>
                          <td className="mono" style={{ color: 'var(--text-primary)', fontWeight: 600 }}>{t.name}</td>
                          <td style={{ maxWidth: 460 }}>{t.description}</td>
                          <td>
                            <button className="btn btn-sm" onClick={() => setExpandedTool(open ? null : key)}>
                              {open ? 'Hide' : 'Schema'}
                            </button>
                          </td>
                        </tr>
                        {open && (
                          <tr>
                            <td colSpan={4}>
                              <pre className="mono" style={{ fontSize: 11, margin: 0, whiteSpace: 'pre-wrap' }}>
                                {JSON.stringify(t.inputSchema, null, 2)}
                              </pre>
                            </td>
                          </tr>
                        )}
                      </React.Fragment>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )
        }
      </ExpandableCard>
    </div>
  );
};
