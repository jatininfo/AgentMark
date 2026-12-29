import React, { useState } from 'react';
import { CandlestickChart, Layers, RefreshCw } from 'lucide-react';
import {
  Bar,
  BarChart,
  CartesianGrid,
  Cell,
  Legend,
  ReferenceLine,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { CandlesResponse, OptionChainResponse } from '../types';
import { formatCompactNumber, formatPrice } from '../lib/format';
import { FuturesChart } from '../components/FuturesChart';
import { TimestampBadge } from '../components/Infographics';

interface Props {
  candles?: CandlesResponse;
  optionChain?: OptionChainResponse;
  timeframe: string;
  onTimeframeChange: (tf: string) => void;
  nowMs: number;
  onSync: () => void;
  busyAction: string | null;
}

export const MarketDataPage: React.FC<Props> = ({
  candles,
  optionChain,
  timeframe,
  onTimeframeChange,
  nowMs,
  onSync,
  busyAction,
}) => {
  const [showEma, setShowEma] = useState(true);
  const [showBands, setShowBands] = useState(true);
  const [showVwap, setShowVwap] = useState(true);

  const rvolSeries = (candles?.candles ?? []).slice(-45).map((c) => ({
    label: new Date(c.timeUtc).toLocaleTimeString('en-IN', { timeZone: 'Asia/Kolkata', hour: '2-digit', minute: '2-digit', hour12: false }),
    rvol: c.rvol,
    squeezed: c.isSqueezed,
  }));

  const oiChartData = (() => {
    if (!optionChain?.available || optionChain.strikes.length === 0) return [];
    const atmIdx = optionChain.strikes.findIndex((s) => s.isAtm);
    const center = atmIdx >= 0 ? atmIdx : Math.floor(optionChain.strikes.length / 2);
    const slice = optionChain.strikes.slice(Math.max(0, center - 8), Math.min(optionChain.strikes.length, center + 9));
    return slice.map((s) => ({
      strike: String(s.strikePrice),
      callOi: s.call?.openInterest ?? 0,
      putOi: s.put?.openInterest ?? 0,
    }));
  })();

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {/* Futures Candlestick Chart */}
      <div className="card">
        <div className="card-header" style={{ flexWrap: 'wrap' }}>
          <div>
            <h2 className="card-title">
              <CandlestickChart size={15} className="info" />
              {candles?.tradingSymbol ?? `${candles?.underlying ?? 'NIFTY'} Futures`} ({timeframe})
            </h2>
            <div className="card-subtitle">
              Session VWAP: <strong className="mono info">{candles?.sessionVwap ? `₹${formatPrice(candles.sessionVwap)}` : '—'}</strong> ·
              Amber <span className="mono warn">SQ</span> dots mark Bollinger inside Keltner Squeeze bars
            </div>
          </div>
          <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
            <div className="segmented">
              {['1m', '5m', '1d'].map((tf) => (
                <button key={tf} className={`seg-btn ${timeframe === tf ? 'active' : ''}`} onClick={() => onTimeframeChange(tf)}>
                  {tf}
                </button>
              ))}
            </div>
            <button className={`btn btn-sm ${showVwap ? 'btn-amber' : ''}`} onClick={() => setShowVwap((v) => !v)}>VWAP</button>
            <button className={`btn btn-sm ${showEma ? 'btn-amber' : ''}`} onClick={() => setShowEma((v) => !v)}>EMA 9/20</button>
            <button className={`btn btn-sm ${showBands ? 'btn-amber' : ''}`} onClick={() => setShowBands((v) => !v)}>BB / KC</button>
            <TimestampBadge utc={candles?.lastCandleAtUtc ?? candles?.generatedAtUtc} nowMs={nowMs} prefix="Candle" />
          </div>
        </div>

        {!candles || candles.candles.length === 0 ? (
          <div className="empty-state" style={{ minHeight: 280, justifyContent: 'center' }}>
            <CandlestickChart size={28} className="muted" />
            <span>{candles?.message ?? 'No candle data loaded yet.'}</span>
            <button className="btn btn-sm" disabled={busyAction !== null} onClick={onSync}>
              <RefreshCw size={12} /> Sync Scrip Master & Warm Up
            </button>
          </div>
        ) : (
          <FuturesChart data={candles} showEma={showEma} showBands={showBands} showVwap={showVwap} />
        )}
      </div>

      {/* RVOL Chart */}
      {rvolSeries.length > 0 && (
        <div className="card">
          <div className="card-header">
            <div>
              <h2 className="card-title">Relative Volume (RVOL) Breakout Meter</h2>
              <div className="card-subtitle">Reference lines: 1.8x Min RVOL (amber) · 2.2x Explosive RVOL (emerald)</div>
            </div>
            <TimestampBadge utc={candles?.generatedAtUtc} nowMs={nowMs} />
          </div>
          <div style={{ width: '100%', height: 190 }}>
            <ResponsiveContainer width="100%" height="100%">
              <BarChart data={rvolSeries}>
                <CartesianGrid stroke="rgba(148,163,184,0.08)" strokeDasharray="3 3" />
                <XAxis dataKey="label" stroke="#64748b" fontSize={10} interval="preserveStartEnd" />
                <YAxis stroke="#64748b" fontSize={11} />
                <ReferenceLine y={1.8} stroke="#f59e0b" strokeDasharray="4 4" />
                <ReferenceLine y={2.2} stroke="#10b981" strokeDasharray="4 4" />
                <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                <Bar dataKey="rvol" name="RVOL" radius={[3, 3, 0, 0]}>
                  {rvolSeries.map((pt, idx) => (
                    <Cell
                      key={idx}
                      fill={pt.rvol >= 2.2 ? '#10b981' : pt.rvol >= 1.8 ? '#f59e0b' : pt.squeezed ? '#38bdf8' : '#475569'}
                    />
                  ))}
                </Bar>
              </BarChart>
            </ResponsiveContainer>
          </div>
        </div>
      )}

      {/* Option Chain Summary & OI Chart */}
      <div className="card">
        <div className="card-header" style={{ flexWrap: 'wrap' }}>
          <div>
            <h2 className="card-title">
              <Layers size={15} className="info" /> Option Chain & Open Interest Analytics
            </h2>
            <div className="card-subtitle">
              {optionChain?.available
                ? `${optionChain.underlying} · Expiry ${optionChain.expiryDate} · Underlying ₹${formatPrice(optionChain.underlyingLastPrice)}`
                : 'Polls every 60s during 09:15–15:00 IST'}
            </div>
          </div>
          <TimestampBadge utc={optionChain?.capturedAtUtc ?? optionChain?.generatedAtUtc} nowMs={nowMs} prefix="Snapshot" staleAfterSec={180} />
        </div>

        {!optionChain?.available ? (
          <div className="empty-state">
            <Layers size={24} className="muted" />
            <span>{optionChain?.message ?? 'No Option Chain snapshot captured yet.'}</span>
          </div>
        ) : (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
            <div className="kv-grid">
              <div className="kv-item">
                <div className="kv-key">ATM Strike / IV</div>
                <div className="kv-val">{optionChain.atmStrike} · {optionChain.atmIv?.toFixed(2)}%</div>
              </div>
              <div className="kv-item">
                <div className="kv-key">Put-Call Ratio (OI / Vol)</div>
                <div className="kv-val">{optionChain.pcrOi?.toFixed(2)} / {optionChain.pcrVolume?.toFixed(2)}</div>
              </div>
              <div className="kv-item">
                <div className="kv-key">Max Pain Strike</div>
                <div className="kv-val warn">{optionChain.maxPainStrike}</div>
              </div>
              <div className="kv-item">
                <div className="kv-key">Total Call / Put OI</div>
                <div className="kv-val">
                  <span className="neg">{formatCompactNumber(optionChain.totalCallOi)}</span> /{' '}
                  <span className="pos">{formatCompactNumber(optionChain.totalPutOi)}</span>
                </div>
              </div>
              <div className="kv-item">
                <div className="kv-key">15m OI Catalyst (Long CE)</div>
                <div className="kv-val" style={{ fontSize: 11.5, fontFamily: 'var(--font-sans)' }}>
                  <span className={`badge ${optionChain.oiCatalystCe?.isCatalystPresent ? 'green' : ''}`}>
                    {optionChain.oiCatalystCe?.isCatalystPresent ? 'PRESENT' : 'NONE'}
                  </span>{' '}
                  {optionChain.oiCatalystCe?.reason}
                </div>
              </div>
              <div className="kv-item">
                <div className="kv-key">15m OI Catalyst (Short PE)</div>
                <div className="kv-val" style={{ fontSize: 11.5, fontFamily: 'var(--font-sans)' }}>
                  <span className={`badge ${optionChain.oiCatalystPe?.isCatalystPresent ? 'green' : ''}`}>
                    {optionChain.oiCatalystPe?.isCatalystPresent ? 'PRESENT' : 'NONE'}
                  </span>{' '}
                  {optionChain.oiCatalystPe?.reason}
                </div>
              </div>
            </div>

            {oiChartData.length > 0 && (
              <div style={{ width: '100%', height: 240 }}>
                <ResponsiveContainer width="100%" height="100%">
                  <BarChart data={oiChartData}>
                    <CartesianGrid stroke="rgba(148,163,184,0.08)" strokeDasharray="3 3" />
                    <XAxis dataKey="strike" stroke="#64748b" fontSize={11} />
                    <YAxis stroke="#64748b" fontSize={11} tickFormatter={(v) => formatCompactNumber(Number(v))} />
                    <Tooltip
                      contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }}
                      formatter={(val) => formatCompactNumber(Number(val ?? 0))}
                    />
                    <Legend wrapperStyle={{ fontSize: 11.5 }} />
                    <Bar dataKey="callOi" name="Call OI (Resistance)" fill="#ef4444" radius={[3, 3, 0, 0]} />
                    <Bar dataKey="putOi" name="Put OI (Support)" fill="#10b981" radius={[3, 3, 0, 0]} />
                  </BarChart>
                </ResponsiveContainer>
              </div>
            )}

            <div className="table-wrap" style={{ maxHeight: 420, overflowY: 'auto' }}>
              <table className="data-table">
                <thead>
                  <tr>
                    <th className="num">CE OI</th>
                    <th className="num">CE Chg</th>
                    <th className="num">CE IV</th>
                    <th className="num">CE Δ</th>
                    <th className="num">CE LTP</th>
                    <th className="center">Strike</th>
                    <th className="num">PE LTP</th>
                    <th className="num">PE Δ</th>
                    <th className="num">PE IV</th>
                    <th className="num">PE Chg</th>
                    <th className="num">PE OI</th>
                  </tr>
                </thead>
                <tbody>
                  {optionChain.strikes.map((row) => (
                    <tr
                      key={row.strikePrice}
                      className={`${row.isAtm ? 'atm-row' : ''} ${row.strikePrice === optionChain.maxPainStrike ? 'maxpain-row' : ''}`}
                    >
                      <td className="num mono">{row.call ? formatCompactNumber(row.call.openInterest) : '—'}</td>
                      <td className={`num mono ${(row.call?.oiChange ?? 0) >= 0 ? 'pos' : 'neg'}`}>
                        {row.call ? formatCompactNumber(row.call.oiChange) : '—'}
                      </td>
                      <td className="num mono">{row.call ? `${row.call.impliedVolatility.toFixed(1)}%` : '—'}</td>
                      <td className="num mono">{row.call?.greeks ? row.call.greeks.delta.toFixed(2) : '—'}</td>
                      <td className="num mono" style={{ color: 'var(--text-primary)' }}>{row.call ? `₹${row.call.lastPrice.toFixed(2)}` : '—'}</td>
                      <td className="center mono strike-cell" style={{ fontWeight: 700, color: row.isAtm ? 'var(--blue)' : 'var(--text-primary)' }}>
                        {row.strikePrice}{row.isAtm ? ' ★' : ''}
                      </td>
                      <td className="num mono" style={{ color: 'var(--text-primary)' }}>{row.put ? `₹${row.put.lastPrice.toFixed(2)}` : '—'}</td>
                      <td className="num mono">{row.put?.greeks ? row.put.greeks.delta.toFixed(2) : '—'}</td>
                      <td className="num mono">{row.put ? `${row.put.impliedVolatility.toFixed(1)}%` : '—'}</td>
                      <td className={`num mono ${(row.put?.oiChange ?? 0) >= 0 ? 'pos' : 'neg'}`}>
                        {row.put ? formatCompactNumber(row.put.oiChange) : '—'}
                      </td>
                      <td className="num mono">{row.put ? formatCompactNumber(row.put.openInterest) : '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        )}
      </div>
    </div>
  );
};
