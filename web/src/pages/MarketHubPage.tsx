import React from 'react';
import { BarChart3, Calendar, Compass, Layers, TrendingUp } from 'lucide-react';
import {
  Bar,
  BarChart,
  CartesianGrid,
  Cell,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { BreadthResponse, MarketIndicesResponse, OiMoverItem } from '../typesUniversal';
import { formatCompactNumber, formatPrice } from '../lib/format';
import { TimestampBadge } from '../components/Infographics';
import { ExpandableCard } from '../components/ExpandableCard';

interface Props {
  indices?: MarketIndicesResponse;
  breadth?: BreadthResponse;
  oiMovers?: { items: OiMoverItem[]; note?: string; generatedAtUtc: string };
  symbolAnalytics?: {
    symbol: string;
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
  nowMs: number;
}

export const MarketHubPage: React.FC<Props> = ({ indices, breadth, oiMovers, symbolAnalytics, nowMs }) => {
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

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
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
          actions={<TimestampBadge utc={symbolAnalytics?.generatedAtUtc} nowMs={nowMs} />}
        >
          {(isFullscreen) =>
            !symbolAnalytics?.smcStructures?.length ? (
              <div className="empty-state">Waiting for intraday candles (&gt;=10 bars) to detect SMC structures.</div>
            ) : (
              <div className="table-wrap" style={isFullscreen ? undefined : { maxHeight: 290, overflowY: 'auto' }}>
                <table className="data-table">
                  <thead><tr><th>Concept</th><th>Dir</th><th>Zone</th><th>Status</th><th>Invalidation</th></tr></thead>
                  <tbody>
                    {(isFullscreen ? symbolAnalytics.smcStructures : symbolAnalytics.smcStructures.slice(0, 15)).map((s, i) => (
                      <tr key={i}>
                        <td className="mono" style={{ color: 'var(--text-primary)' }}>{s.conceptType}</td>
                        <td><span className={`badge ${s.direction === 'BULLISH' || s.direction === 'DISCOUNT' ? 'green' : s.direction === 'BEARISH' || s.direction === 'PREMIUM' ? 'red' : ''}`}>{s.direction}</span></td>
                        <td className="mono">₹{s.priceLow.toFixed(1)}–{s.priceHigh.toFixed(1)}</td>
                        <td><span className="badge blue">{s.status}</span></td>
                        <td className="mono">₹{s.invalidationPrice.toFixed(1)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )
          }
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
