import React, { useMemo, useState } from 'react';
import { LayoutGrid, RefreshCw, Search, TrendingDown, TrendingUp } from 'lucide-react';
import { Line, LineChart, ResponsiveContainer, Tooltip, YAxis } from 'recharts';
import { formatPrice } from '../lib/format';
import { ExpandableCard } from '../components/ExpandableCard';
import { TimestampBadge } from '../components/Infographics';

export interface MarketMapBasketOption {
  id: string;
  label: string;
  watchlistId?: string;
  count: number;
}

export interface MarketMapSparkPoint {
  t: string;
  p: number;
}

export interface MarketMapStockItem {
  symbol: string;
  securityId: string;
  ltp: number | null;
  open: number | null;
  high: number | null;
  low: number | null;
  previousClose: number | null;
  change: number | null;
  changePct: number | null;
  volume: number | null;
  provider: string;
  quality: string;
  retrievedAtUtc: string;
  sparkline: MarketMapSparkPoint[];
}

export interface MarketMapResponse {
  basket: string;
  watchlistId?: string | null;
  baskets: MarketMapBasketOption[];
  items: MarketMapStockItem[];
  count: number;
  generatedAtUtc: string;
}

interface Props {
  data?: MarketMapResponse;
  selectedBasket: string;
  onSelectBasket: (basket: string) => void;
  onRefresh: () => void;
  isFetching: boolean;
  nowMs: number;
}

export const MarketMapPage: React.FC<Props> = ({
  data,
  selectedBasket,
  onSelectBasket,
  onRefresh,
  isFetching,
  nowMs,
}) => {
  const [search, setSearch] = useState('');
  const [sortBy, setSortBy] = useState<'pctDesc' | 'pctAsc' | 'symbol'>('pctDesc');

  const baskets = data?.baskets ?? [
    { id: 'NIFTY50', label: 'NIFTY 50 / Equity Universe', count: 0 },
    { id: 'BANKNIFTY', label: 'BANK NIFTY Constituents', count: 12 },
    { id: 'STOCK_BASKET', label: 'Configured Stock Basket', count: 0 },
  ];

  const filteredItems = useMemo(() => {
    const q = search.trim().toUpperCase();
    const list = (data?.items ?? []).filter((it) => !q || it.symbol.toUpperCase().includes(q));
    return [...list].sort((a, b) => {
      if (sortBy === 'symbol') return a.symbol.localeCompare(b.symbol);
      const ap = a.changePct ?? -9999;
      const bp = b.changePct ?? -9999;
      return sortBy === 'pctDesc' ? bp - ap : ap - bp;
    });
  }, [data?.items, search, sortBy]);

  const gainers = (data?.items ?? []).filter((i) => (i.changePct ?? 0) > 0).length;
  const losers = (data?.items ?? []).filter((i) => (i.changePct ?? 0) < 0).length;
  const liveCount = (data?.items ?? []).filter((i) => i.quality === 'Valid').length;

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      <ExpandableCard
        title={
          <>
            <LayoutGrid size={14} className="accent" /> Market Map — Live Basket Heatmap &amp; Cards
          </>
        }
        subtitle="Real-time quotes (DhanHQ live ticks + NSE MCP fallback), day range &amp; price trend per stock"
        actions={
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
            <select
              className="input"
              value={selectedBasket}
              onChange={(e) => onSelectBasket(e.target.value)}
              style={{ minWidth: 200 }}
              aria-label="Select Basket"
            >
              {baskets.map((b) => (
                <option key={b.id} value={b.id}>
                  {b.label} ({b.count})
                </option>
              ))}
            </select>
            <button
              type="button"
              className="btn btn-sm"
              onClick={onRefresh}
              disabled={isFetching}
              title="Refresh quotes now"
            >
              <RefreshCw size={12} className={isFetching ? 'spin' : undefined} /> Refresh
            </button>
            <TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} />
          </div>
        }
      >
        {(isFullscreen) => (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            {/* Summary & Filter Bar */}
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, alignItems: 'center', justifyContent: 'space-between' }}>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, alignItems: 'center' }}>
                <span className="badge">{filteredItems.length} / {data?.count ?? 0} Stocks</span>
                <span className="badge green"><TrendingUp size={11} /> Gainers: {gainers}</span>
                <span className="badge red"><TrendingDown size={11} /> Losers: {losers}</span>
                <span className="badge blue">Live/Valid: {liveCount}</span>
              </div>
              <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
                <div style={{ position: 'relative' }}>
                  <Search size={13} style={{ position: 'absolute', left: 9, top: '50%', transform: 'translateY(-50%)', color: 'var(--text-muted)' }} />
                  <input
                    className="input"
                    value={search}
                    onChange={(e) => setSearch(e.target.value)}
                    placeholder="Filter symbol..."
                    style={{ paddingLeft: 28, width: 165 }}
                  />
                </div>
                <select className="input" value={sortBy} onChange={(e) => setSortBy(e.target.value as any)}>
                  <option value="pctDesc">% Change ↓</option>
                  <option value="pctAsc">% Change ↑</option>
                  <option value="symbol">Symbol A–Z</option>
                </select>
              </div>
            </div>

            {!filteredItems.length ? (
              <div className="empty-state">
                No stocks found in this basket. Add items to your watchlist or select another basket above.
              </div>
            ) : (
              <div
                style={{
                  display: 'grid',
                  gridTemplateColumns: isFullscreen
                    ? 'repeat(auto-fill, minmax(225px, 1fr))'
                    : 'repeat(auto-fill, minmax(205px, 1fr))',
                  gap: 10,
                }}
              >
                {filteredItems.map((stock) => {
                  const pct = stock.changePct ?? 0;
                  const chg = stock.change ?? 0;
                  const isPos = pct > 0 || (pct === 0 && chg > 0);
                  const isNeg = pct < 0 || (pct === 0 && chg < 0);
                  const accent = isPos ? '#22c55e' : isNeg ? '#ef4444' : '#94a3b8';
                  const bgTint = isPos
                    ? 'rgba(34, 197, 94, 0.08)'
                    : isNeg
                    ? 'rgba(239, 68, 68, 0.08)'
                    : 'rgba(148, 163, 184, 0.05)';
                  const borderTint = isPos
                    ? 'rgba(34, 197, 94, 0.35)'
                    : isNeg
                    ? 'rgba(239, 68, 68, 0.35)'
                    : 'var(--border-subtle)';

                  const low = stock.low ?? stock.ltp ?? 0;
                  const high = stock.high ?? stock.ltp ?? 0;
                  const ltp = stock.ltp ?? 0;
                  const rangeSpan = high - low;
                  const rangePct = rangeSpan > 0 && ltp > 0 ? Math.max(0, Math.min(100, ((ltp - low) / rangeSpan) * 100)) : 50;

                  const spark = stock.sparkline.map((pt, idx) => ({ idx, p: pt.p }));
                  const prices = spark.map((s) => s.p);
                  const minP = prices.length ? Math.min(...prices) : 0;
                  const maxP = prices.length ? Math.max(...prices) : 0;

                  return (
                    <div
                      key={stock.symbol}
                      style={{
                        background: bgTint,
                        border: `1px solid ${borderTint}`,
                        borderRadius: 10,
                        padding: '10px 12px',
                        display: 'flex',
                        flexDirection: 'column',
                        gap: 6,
                        transition: 'transform 0.15s ease, border-color 0.15s ease',
                      }}
                    >
                      {/* Header: Symbol & % Change */}
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 6 }}>
                        <strong className="mono" style={{ fontSize: 13.5, color: 'var(--text-primary)' }}>
                          {stock.symbol}
                        </strong>
                        <span
                          className="mono"
                          style={{
                            fontSize: 11.5,
                            fontWeight: 700,
                            color: accent,
                            background: isPos ? 'rgba(34,197,94,0.14)' : isNeg ? 'rgba(239,68,68,0.14)' : 'rgba(148,163,184,0.12)',
                            padding: '2px 6px',
                            borderRadius: 5,
                          }}
                        >
                          {stock.changePct !== null ? `${pct >= 0 ? '+' : ''}${pct.toFixed(2)}%` : '—'}
                        </span>
                      </div>

                      {/* Price & Change */}
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'baseline' }}>
                        <span className="mono" style={{ fontSize: 16, fontWeight: 700, color: accent }}>
                          {stock.ltp !== null ? `₹${formatPrice(stock.ltp)}` : '—'}
                        </span>
                        <span className="mono" style={{ fontSize: 11, color: accent }}>
                          {stock.change !== null ? `${chg >= 0 ? '+' : ''}₹${chg.toFixed(2)}` : stock.quality}
                        </span>
                      </div>

                      {/* Mini Line Chart */}
                      <div style={{ height: 48, width: '100%' }}>
                        {spark.length >= 2 ? (
                          <ResponsiveContainer width="100%" height="100%">
                            <LineChart data={spark} margin={{ top: 4, right: 2, left: 2, bottom: 2 }}>
                              <YAxis domain={[minP * 0.999, maxP * 1.001]} hide />
                              <Tooltip
                                contentStyle={{ background: '#0f172a', border: '1px solid rgba(255,255,255,0.15)', borderRadius: 6, fontSize: 11, padding: '4px 8px' }}
                                formatter={(v: any) => [`₹${Number(v).toFixed(2)}`, stock.symbol]}
                                labelFormatter={() => ''}
                              />
                              <Line
                                type="monotone"
                                dataKey="p"
                                stroke={accent}
                                strokeWidth={1.8}
                                dot={false}
                                isAnimationActive={false}
                              />
                            </LineChart>
                          </ResponsiveContainer>
                        ) : (
                          <div style={{ height: '100%', display: 'flex', alignItems: 'center', justifyContent: 'center', fontSize: 10.5, color: 'var(--text-muted)', borderBottom: '1px dashed rgba(255,255,255,0.08)' }}>
                            {stock.ltp !== null ? 'Awaiting trend bars' : 'No quote'}
                          </div>
                        )}
                      </div>

                      {/* Day Range Bar */}
                      <div>
                        <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10, color: 'var(--text-muted)', marginBottom: 3 }} className="mono">
                          <span>L: {stock.low !== null ? `₹${stock.low.toFixed(1)}` : '—'}</span>
                          <span>H: {stock.high !== null ? `₹${stock.high.toFixed(1)}` : '—'}</span>
                        </div>
                        <div style={{ position: 'relative', height: 5, borderRadius: 99, background: 'rgba(255,255,255,0.10)' }}>
                          <div
                            style={{
                              position: 'absolute',
                              left: 0,
                              top: 0,
                              bottom: 0,
                              width: `${rangePct}%`,
                              borderRadius: 99,
                              background: accent,
                              opacity: 0.55,
                            }}
                          />
                          {stock.ltp !== null && rangeSpan > 0 && (
                            <div
                              style={{
                                position: 'absolute',
                                top: '50%',
                                left: `${rangePct}%`,
                                transform: 'translate(-50%, -50%)',
                                width: 8,
                                height: 8,
                                borderRadius: '50%',
                                background: accent,
                                border: '1.5px solid #0b0f19',
                              }}
                            />
                          )}
                        </div>
                      </div>

                      {/* Footer: Open / Prev Close / Provider */}
                      <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10, color: 'var(--text-muted)', paddingTop: 2 }} className="mono">
                        <span>O: {stock.open !== null ? stock.open.toFixed(1) : '—'} · PC: {stock.previousClose !== null ? stock.previousClose.toFixed(1) : '—'}</span>
                        <span>{stock.provider}</span>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        )}
      </ExpandableCard>
    </div>
  );
};
