import React, { useState } from 'react';
import { AlertTriangle, BarChart3, Calendar, Compass, Layers, LineChart as LineChartIcon, Table2, TrendingUp } from 'lucide-react';
import {
  Area,
  Bar,
  BarChart,
  CartesianGrid,
  Cell,
  ComposedChart,
  Line,
  ReferenceArea,
  ReferenceLine,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { BreadthResponse, MarketIndicesResponse, OiMoverItem } from '../typesUniversal';
import { formatCompactNumber, formatIstTime, formatPrice } from '../lib/format';
import { TimestampBadge } from '../components/Infographics';
import { ExpandableCard } from '../components/ExpandableCard';
import { UnderlyingScoreBars } from '../components/UnderlyingScoreBars';
import { useUnderlyingScores } from '../hooks/useUnderlyingScores';

interface BackendErrorItem {
  source: string;
  message: string;
  exceptionType?: string;
}

interface Props {
  indices?: MarketIndicesResponse & { errors?: BackendErrorItem[]; error?: string | null };
  breadth?: BreadthResponse & { error?: string | null };
  oiMovers?: { items: OiMoverItem[]; note?: string; error?: string | null; generatedAtUtc: string };
  symbolAnalytics?: {
    symbol: string;
    error?: string | null;
    candles?: Array<{
      timestampUtc: string;
      open: number;
      high: number;
      low: number;
      close: number;
      volume: number;
    }>;
    volumeProfile?: {
      pointOfControl: number;
      valueAreaHigh: number;
      valueAreaLow: number;
      sessionVwap: number;
      anchoredVwap: number;
      vwapUpperBand: number;
      vwapLowerBand: number;
      bins: Array<{ item1?: number; priceLevel?: number; item2?: number; volume?: number; item3?: string; nodeType?: string }>;
      isOhlcvApproximation: boolean;
      disclaimer: string;
    } | null;
    smcStructures?: Array<{
      conceptType: string;
      direction: string;
      timeframe: string;
      priceLow: number;
      priceHigh: number;
      detectionRule: string;
      status: string;
      invalidationPrice: number;
      isActive: boolean;
    }>;
    generatedAtUtc: string;
  };
  queryErrors?: Array<{ source: string; error: unknown }>;
  nowMs: number;
}

export const MarketHubPage: React.FC<Props> = ({ indices, breadth, oiMovers, symbolAnalytics, queryErrors, nowMs }) => {
  const [smcView, setSmcView] = useState<'chart' | 'table'>('chart');
  const b = breadth?.breadth;
  const dmaChart = b
    ? [
        { label: '> 20 DMA', count: b.aboveSma20 },
        { label: '> 50 DMA', count: b.aboveSma50 },
        { label: '> 200 DMA', count: b.aboveSma200 },
        { label: '52W High', count: b.new52WeekHighs },
        { label: '52W Low', count: b.new52WeekLows },
      ]
    : [];

  const vpBins = (symbolAnalytics?.volumeProfile?.bins ?? []).map((bin) => ({
    price: String(bin.priceLevel ?? bin.item1 ?? 0),
    volume: Number(bin.volume ?? bin.item2 ?? 0),
    type: bin.nodeType ?? bin.item3 ?? 'NORMAL',
  }));

  const interpColor = (interp: string) =>
    interp === 'Long Buildup' ? 'green'
      : interp === 'Short Buildup' ? 'red'
      : interp === 'Short Covering' ? 'blue'
      : interp === 'Long Unwinding' ? 'amber' : '';

  const allErrors: Array<{ source: string; message: string }> = [];
  for (const qe of queryErrors ?? []) {
    const msg = qe.error instanceof Error ? qe.error.message : String(qe.error);
    allErrors.push({ source: qe.source, message: msg });
  }
  for (const be of indices?.errors ?? []) {
    allErrors.push({ source: `Indices (${be.source})`, message: be.exceptionType ? `[${be.exceptionType}] ${be.message}` : be.message });
  }
  if (breadth?.error) {
    allErrors.push({ source: 'Market Breadth', message: breadth.error });
  }
  if (oiMovers?.error) {
    allErrors.push({ source: 'OI Movers', message: oiMovers.error });
  }
  if (symbolAnalytics?.error) {
    allErrors.push({ source: `Candles & SMC (${symbolAnalytics.symbol})`, message: symbolAnalytics.error });
  }

  const { getScore } = useUnderlyingScores([
    ...(indices?.indices ?? []).map((i) => i.symbol),
    symbolAnalytics?.symbol,
  ]);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {allErrors.length > 0 && (
        <div
          className="card"
          style={{
            borderColor: 'rgba(239, 68, 68, 0.5)',
            background: 'rgba(239, 68, 68, 0.08)',
            display: 'flex',
            flexDirection: 'column',
            gap: 6,
          }}
        >
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, color: '#f87171', fontWeight: 600, fontSize: 13 }}>
            <AlertTriangle size={15} /> Market Hub Errors ({allErrors.length})
          </div>
          {allErrors.map((e, idx) => (
            <div key={idx} className="mono" style={{ fontSize: 12, color: 'var(--text-primary)', wordBreak: 'break-word' }}>
              <strong>{e.source}:</strong> {e.message}
            </div>
          ))}
        </div>
      )}
      {/* Indices & Trading Session */}
      <div className="grid-kpi">
        {(indices?.indices ?? []).map((idx) => (
          <div key={idx.symbol} className="card kpi-card">
            <div className="kpi-top">
              <span className="kpi-label">{idx.symbol}</span>
              <span className={`badge ${idx.quality === 'Valid' ? 'green' : 'amber'}`}>{idx.quality}</span>
            </div>
            <div className="kpi-value">{idx.ltp !== null ? formatPrice(idx.ltp) : '—'}</div>
            <div className="kpi-meta">
              <span>{idx.regime ?? idx.provider}</span>
              {idx.slope5Day !== undefined && <span className="mono">5D: {idx.slope5Day >= 0 ? '+' : ''}{idx.slope5Day.toFixed(2)}</span>}
            </div>
            <UnderlyingScoreBars score={getScore(idx.symbol)} compact />
            <TimestampBadge utc={indices?.generatedAtUtc} nowMs={nowMs} prefix="Updated" />
          </div>
        ))}
        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">NSE Calendar</span>
            <Calendar size={14} className="info" />
          </div>
          <div className="kpi-value" style={{ fontSize: 18 }}>
            {indices?.isMarketOpen ? 'MARKET OPEN' : indices?.session?.isTradingDay ? 'AFTER HOURS' : 'CLOSED'}
          </div>
          <div className="kpi-meta">
            <span>Last completed: <strong className="mono">{indices?.latestCompletedSession ?? '—'}</strong></span>
          </div>
          <TimestampBadge utc={indices?.generatedAtUtc} nowMs={nowMs} />
        </div>
      </div>

      {/* Breadth & Upcoming Holidays */}
      <div className="grid-12">
        <div className="card span-7">
          <div className="card-header">
            <div>
              <h2 className="card-title"><BarChart3 size={14} className="info" /> Market Breadth & DMA Participation</h2>
              <div className="card-subtitle">{b ? `Universe: ${b.universe} (${b.totalEvaluated} stocks) · A/D Ratio: ${b.advanceDeclineRatio.toFixed(2)}` : 'Run BREADTH_SECTOR or NSE_EOD scanner to compute breadth'}</div>
            </div>
            <TimestampBadge utc={b?.capturedAtUtc ?? breadth?.generatedAtUtc} nowMs={nowMs} />
          </div>
          {!b ? (
            <div className="empty-state">No breadth snapshot recorded yet. Live quotes from DhanHQ are required to compute participation.</div>
          ) : (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <div className="kv-grid">
                <div className="kv-item"><div className="kv-key">Advancers</div><div className="kv-val pos">{b.advancers}</div></div>
                <div className="kv-item"><div className="kv-key">Decliners</div><div className="kv-val neg">{b.decliners}</div></div>
                <div className="kv-item"><div className="kv-key">Unchanged</div><div className="kv-val">{b.unchanged}</div></div>
                <div className="kv-item"><div className="kv-key">A/D Ratio</div><div className="kv-val info">{b.advanceDeclineRatio.toFixed(2)}</div></div>
              </div>
              <div style={{ width: '100%', height: 190 }}>
                <ResponsiveContainer width="100%" height="100%">
                  <BarChart data={dmaChart}>
                    <CartesianGrid stroke="rgba(148,163,184,0.08)" strokeDasharray="3 3" />
                    <XAxis dataKey="label" stroke="#64748b" fontSize={11} />
                    <YAxis stroke="#64748b" fontSize={11} allowDecimals={false} />
                    <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                    <Bar dataKey="count" radius={[5, 5, 0, 0]} fill="#38bdf8" />
                  </BarChart>
                </ResponsiveContainer>
              </div>
            </div>
          )}
        </div>

        <div className="card span-5">
          <div className="card-header">
            <div>
              <h2 className="card-title"><Calendar size={14} className="warn" /> Upcoming NSE Holidays</h2>
              <div className="card-subtitle">{indices?.session?.source ?? 'Official NSE Calendar'}</div>
            </div>
          </div>
          {!indices?.upcomingHolidays?.length ? (
            <div className="empty-state">No upcoming holidays in the loaded calendar window.</div>
          ) : (
            <div className="table-wrap" style={{ maxHeight: 260, overflowY: 'auto' }}>
              <table className="data-table">
                <thead><tr><th>Date</th><th>Holiday</th></tr></thead>
                <tbody>
                  {indices.upcomingHolidays.map((h) => (
                    <tr key={h.sessionDateIst}>
                      <td className="mono" style={{ color: 'var(--text-primary)' }}>{h.sessionDateIst}</td>
                      <td>{h.holidayName ?? 'Holiday'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      </div>

      {/* Volume Profile & SMC */}
      <div className="grid-12">
        <div className="card span-6">
          <div className="card-header">
            <div>
              <h2 className="card-title"><Layers size={14} className="info" /> Volume Profile & VWAP ({symbolAnalytics?.symbol ?? 'NIFTY'})</h2>
              <div className="card-subtitle">{symbolAnalytics?.volumeProfile?.disclaimer ?? 'OHLCV typical-price distribution (approximation)'}</div>
            </div>
            <TimestampBadge utc={symbolAnalytics?.generatedAtUtc} nowMs={nowMs} />
          </div>
          {vpBins.length === 0 ? (
            <div className="empty-state">No intraday candles loaded yet to build Volume Profile.</div>
          ) : (
            <>
              <div className="kv-grid" style={{ marginBottom: 12 }}>
                <div className="kv-item"><div className="kv-key">POC</div><div className="kv-val warn">₹{formatPrice(symbolAnalytics?.volumeProfile?.pointOfControl)}</div></div>
                <div className="kv-item"><div className="kv-key">VAH / VAL</div><div className="kv-val">₹{formatPrice(symbolAnalytics?.volumeProfile?.valueAreaHigh)} / ₹{formatPrice(symbolAnalytics?.volumeProfile?.valueAreaLow)}</div></div>
                <div className="kv-item"><div className="kv-key">VWAP / Anchored</div><div className="kv-val info">₹{formatPrice(symbolAnalytics?.volumeProfile?.sessionVwap)} / ₹{formatPrice(symbolAnalytics?.volumeProfile?.anchoredVwap)}</div></div>
              </div>
              <div style={{ width: '100%', height: 220 }}>
                <ResponsiveContainer width="100%" height="100%">
                  <BarChart data={vpBins} layout="vertical">
                    <XAxis type="number" stroke="#64748b" fontSize={10} tickFormatter={(v) => formatCompactNumber(Number(v))} />
                    <YAxis type="category" dataKey="price" stroke="#94a3b8" fontSize={10} width={72} />
                    <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                    <Bar dataKey="volume" radius={[0, 4, 4, 0]}>
                      {vpBins.map((b, i) => (
                        <Cell key={i} fill={b.type === 'POC' ? '#f59e0b' : b.type === 'HVN' ? '#10b981' : b.type === 'LVN' ? '#475569' : '#38bdf8'} />
                      ))}
                    </Bar>
                  </BarChart>
                </ResponsiveContainer>
              </div>
            </>
          )}
        </div>

        <ExpandableCard
          className="span-6"
          title={<><Compass size={14} className="warn" /> Smart Money Concepts (Model Outputs)</>}
          subtitle="FVG, BOS, Order Blocks, Liquidity Sweeps, EQH/EQL — configurable heuristic outputs"
          actions={
            <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
              <div className="btn-group" style={{ display: 'inline-flex', borderRadius: 6, overflow: 'hidden', border: '1px solid var(--border-subtle)' }}>
                <button
                  type="button"
                  className={`btn btn-sm ${smcView === 'chart' ? 'btn-primary' : ''}`}
                  style={{ border: 'none', borderRadius: 0 }}
                  onClick={() => setSmcView('chart')}
                  title="Chart View"
                >
                  <LineChartIcon size={12} /> Chart
                </button>
                <button
                  type="button"
                  className={`btn btn-sm ${smcView === 'table' ? 'btn-primary' : ''}`}
                  style={{ border: 'none', borderRadius: 0 }}
                  onClick={() => setSmcView('table')}
                  title="Table View"
                >
                  <Table2 size={12} /> Table
                </button>
              </div>
              <TimestampBadge utc={symbolAnalytics?.generatedAtUtc} nowMs={nowMs} />
            </div>
          }
        >
          {(isFullscreen) => {
            const structures = symbolAnalytics?.smcStructures ?? [];
            const candles = (symbolAnalytics?.candles ?? []).slice(isFullscreen ? -120 : -60);
            if (!structures.length) {
              return <div className="empty-state">Waiting for intraday candles (&gt;=10 bars) to detect SMC structures.</div>;
            }
            if (smcView === 'table' || !candles.length) {
              return (
                <div className="table-wrap" style={isFullscreen ? undefined : { maxHeight: 290, overflowY: 'auto' }}>
                  <table className="data-table">
                    <thead><tr><th>Concept</th><th>TF</th><th>Dir</th><th>Zone</th><th>Status</th><th>Invalidation</th><th>Rule</th></tr></thead>
                    <tbody>
                      {(isFullscreen ? structures : structures.slice(0, 15)).map((s, i) => (
                        <tr key={i}>
                          <td className="mono" style={{ color: 'var(--text-primary)' }}>{s.conceptType}</td>
                          <td className="mono">{s.timeframe}</td>
                          <td><span className={`badge ${s.direction === 'BULLISH' || s.direction === 'DISCOUNT' ? 'green' : s.direction === 'BEARISH' || s.direction === 'PREMIUM' ? 'red' : ''}`}>{s.direction}</span></td>
                          <td className="mono">₹{s.priceLow.toFixed(1)}–{s.priceHigh.toFixed(1)}</td>
                          <td><span className={`badge ${s.isActive ? 'blue' : ''}`}>{s.status}</span></td>
                          <td className="mono">₹{s.invalidationPrice.toFixed(1)}</td>
                          <td style={{ fontSize: 11, color: 'var(--text-muted)' }}>{s.detectionRule}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              );
            }

            const chartData = candles.map((c) => ({
              time: formatIstTime(c.timestampUtc),
              close: c.close,
              high: c.high,
              low: c.low,
              open: c.open,
            }));
            const allPrices = [
              ...candles.flatMap((c) => [c.low, c.high]),
              ...structures.slice(0, isFullscreen ? 20 : 8).flatMap((s) => [s.priceLow, s.priceHigh, s.invalidationPrice].filter((v) => v > 0)),
            ];
            const minP = Math.min(...allPrices);
            const maxP = Math.max(...allPrices);
            const pad = (maxP - minP) * 0.04 || 10;
            const visibleStructures = isFullscreen ? structures.slice(0, 18) : structures.slice(0, 8);
            const bullishCount = structures.filter((s) => s.direction === 'BULLISH' || s.direction === 'DISCOUNT').length;
            const bearishCount = structures.filter((s) => s.direction === 'BEARISH' || s.direction === 'PREMIUM').length;
            const activeCount = structures.filter((s) => s.isActive).length;

            return (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, alignItems: 'center', fontSize: 11.5 }}>
                  <span className="badge">{symbolAnalytics?.symbol ?? 'NIFTY'} · {candles.length} bars</span>
                  <span className="badge green">Bullish/Discount: {bullishCount}</span>
                  <span className="badge red">Bearish/Premium: {bearishCount}</span>
                  <span className="badge blue">Active: {activeCount}</span>
                  <span className="muted" style={{ marginLeft: 'auto', fontSize: 11 }}>Shaded = Zones · Dashed = Invalidation</span>
                </div>

                <ResponsiveContainer width="100%" height={isFullscreen ? 420 : 230}>
                  <ComposedChart data={chartData} margin={{ top: 8, right: 16, left: 4, bottom: 0 }}>
                    <CartesianGrid strokeDasharray="3 3" stroke="rgba(255,255,255,0.06)" />
                    <XAxis dataKey="time" tick={{ fontSize: 10, fill: '#888' }} minTickGap={24} />
                    <YAxis
                      domain={[minP - pad, maxP + pad]}
                      tick={{ fontSize: 10, fill: '#888' }}
                      tickFormatter={(v: number) => `₹${v.toFixed(0)}`}
                      width={62}
                    />
                    <Tooltip
                      contentStyle={{ background: '#111622', border: '1px solid rgba(255,255,255,0.14)', borderRadius: 8, fontSize: 11.5 }}
                      formatter={(val: any, name: any) => [`₹${Number(val).toFixed(2)}`, String(name ?? '')]}
                    />
                    {visibleStructures.map((s, idx) => {
                      const isBull = s.direction === 'BULLISH' || s.direction === 'DISCOUNT';
                      const isBear = s.direction === 'BEARISH' || s.direction === 'PREMIUM';
                      const color = isBull ? '#22c55e' : isBear ? '#ef4444' : '#38bdf8';
                      const y1 = Math.min(s.priceLow, s.priceHigh);
                      const y2 = Math.max(s.priceLow, s.priceHigh);
                      return (
                        <React.Fragment key={`${s.conceptType}-${idx}`}>
                          {y2 > y1 ? (
                            <ReferenceArea
                              y1={y1}
                              y2={y2}
                              fill={color}
                              fillOpacity={s.isActive ? 0.14 : 0.06}
                              stroke={color}
                              strokeOpacity={s.isActive ? 0.65 : 0.3}
                              strokeDasharray={s.isActive ? undefined : '3 3'}
                              label={isFullscreen ? { value: `${s.conceptType} (${s.direction})`, position: 'insideTopRight', fill: color, fontSize: 10 } : undefined}
                            />
                          ) : (
                            <ReferenceLine
                              y={y1}
                              stroke={color}
                              strokeDasharray="4 3"
                              label={isFullscreen ? { value: `${s.conceptType}`, position: 'right', fill: color, fontSize: 10 } : undefined}
                            />
                          )}
                          {s.isActive && s.invalidationPrice > 0 && (
                            <ReferenceLine
                              y={s.invalidationPrice}
                              stroke={color}
                              strokeOpacity={0.5}
                              strokeDasharray="2 4"
                            />
                          )}
                        </React.Fragment>
                      );
                    })}
                    <Area type="monotone" dataKey="close" fill="rgba(56, 189, 248, 0.10)" stroke="none" />
                    <Line type="monotone" dataKey="close" name="Close" stroke="#38bdf8" strokeWidth={2} dot={false} />
                  </ComposedChart>
                </ResponsiveContainer>

                <div className="table-wrap" style={{ maxHeight: isFullscreen ? 260 : 120, overflowY: 'auto' }}>
                  <table className="data-table">
                    <thead>
                      <tr><th>Concept</th><th>TF</th><th>Dir</th><th>Zone</th><th>Status</th><th>Invalidation</th>{isFullscreen && <th>Detection Rule</th>}</tr>
                    </thead>
                    <tbody>
                      {visibleStructures.map((s, i) => (
                        <tr key={i}>
                          <td className="mono" style={{ color: 'var(--text-primary)' }}>{s.conceptType}</td>
                          <td className="mono">{s.timeframe}</td>
                          <td><span className={`badge ${s.direction === 'BULLISH' || s.direction === 'DISCOUNT' ? 'green' : s.direction === 'BEARISH' || s.direction === 'PREMIUM' ? 'red' : ''}`}>{s.direction}</span></td>
                          <td className="mono">₹{s.priceLow.toFixed(1)}–{s.priceHigh.toFixed(1)}</td>
                          <td><span className={`badge ${s.isActive ? 'blue' : ''}`}>{s.status}</span></td>
                          <td className="mono">₹{s.invalidationPrice.toFixed(1)}</td>
                          {isFullscreen && <td style={{ fontSize: 11, color: 'var(--text-muted)' }}>{s.detectionRule}</td>}
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </div>
            );
          }}
        </ExpandableCard>
      </div>

      {/* OI Movers */}
      <ExpandableCard
        title={<><TrendingUp size={14} className="pos" /> Derivatives OI Movers & Buildup Classifier</>}
        subtitle={oiMovers?.note ?? 'Heuristics: Long/Short Buildup, Short Covering, Long Unwinding'}
        actions={<TimestampBadge utc={oiMovers?.generatedAtUtc} nowMs={nowMs} />}
      >
        {(isFullscreen) =>
          !oiMovers?.items?.length ? (
            <div className="empty-state">No option-chain OI snapshots available yet.</div>
          ) : (
            <div className="table-wrap" style={isFullscreen ? undefined : { maxHeight: 340, overflowY: 'auto' }}>
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Contract</th>
                    <th>Interpretation</th>
                    <th className="num">LTP</th>
                    <th className="num">Price Chg %</th>
                    <th className="num">OI</th>
                    <th className="num">OI Chg</th>
                    <th className="num">OI Chg %</th>
                  </tr>
                </thead>
                <tbody>
                  {(isFullscreen ? oiMovers.items : oiMovers.items.slice(0, 20)).map((m) => (
                    <tr key={m.symbol}>
                      <td className="mono" style={{ color: 'var(--text-primary)' }}>{m.symbol}</td>
                      <td><span className={`badge ${interpColor(m.interpretation)}`}>{m.interpretation}</span></td>
                      <td className="num mono">₹{m.lastPrice.toFixed(2)}</td>
                      <td className={`num mono ${m.priceChangePct >= 0 ? 'pos' : 'neg'}`}>{m.priceChangePct >= 0 ? '+' : ''}{m.priceChangePct.toFixed(2)}%</td>
                      <td className="num mono">{formatCompactNumber(m.openInterest)}</td>
                      <td className={`num mono ${m.oiChange >= 0 ? 'pos' : 'neg'}`}>{formatCompactNumber(m.oiChange)}</td>
                      <td className={`num mono ${m.oiChangePct >= 0 ? 'pos' : 'neg'}`}>{m.oiChangePct >= 0 ? '+' : ''}{m.oiChangePct.toFixed(1)}%</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )
        }
      </ExpandableCard>
    </div>
  );
};
