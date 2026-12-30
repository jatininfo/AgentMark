import React, { useEffect, useState } from 'react';
import { AlertTriangle, CandlestickChart, Layers, RefreshCw, Search, X } from 'lucide-react';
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
import { api } from '../lib/api';
import { formatCompactNumber, formatPrice } from '../lib/format';
import { FuturesChart } from '../components/FuturesChart';
import { TimestampBadge } from '../components/Infographics';
import { ExpandableCard } from '../components/ExpandableCard';
import { UnderlyingScoreBars } from '../components/UnderlyingScoreBars';
import { useUnderlyingScores } from '../hooks/useUnderlyingScores';

interface SymbolSuggestion {
  symbol: string;
  tradingSymbol: string;
  displayName: string;
}

interface Props {
  candles?: CandlesResponse;
  optionChain?: OptionChainResponse;
  symbol: string;
  onSymbolChange: (sym: string) => void;
  timeframe: string;
  onTimeframeChange: (tf: string) => void;
  nowMs: number;
  onSync: () => void;
  busyAction: string | null;
  error?: unknown;
}

const QUICK_SYMBOLS = [
  { label: 'NIFTY (Near Future)', value: '' },
  { label: 'BANKNIFTY', value: 'BANKNIFTY' },
  { label: 'FINNIFTY', value: 'FINNIFTY' },
  { label: 'RELIANCE', value: 'RELIANCE' },
  { label: 'TCS', value: 'TCS' },
  { label: 'HDFCBANK', value: 'HDFCBANK' },
  { label: 'INFY', value: 'INFY' },
  { label: 'GOLD', value: 'GOLD' },
];

export const MarketDataPage: React.FC<Props> = ({
  candles,
  optionChain,
  symbol,
  onSymbolChange,
  timeframe,
  onTimeframeChange,
  nowMs,
  onSync,
  busyAction,
  error,
}) => {
  const [showEma, setShowEma] = useState(true);
  const [showBands, setShowBands] = useState(true);
  const [showVwap, setShowVwap] = useState(true);
  const [strikeRange, setStrikeRange] = useState<number>(10); // 0 = All
  const [showExtendedCols, setShowExtendedCols] = useState(false);

  const [inputSym, setInputSym] = useState(symbol);
  const [suggestions, setSuggestions] = useState<SymbolSuggestion[]>([]);
  const [showSuggestions, setShowSuggestions] = useState(false);

  useEffect(() => {
    setInputSym(symbol);
  }, [symbol]);

  useEffect(() => {
    const q = inputSym.trim();
    if (!q || !showSuggestions) {
      setSuggestions([]);
      return;
    }
    const handle = setTimeout(async () => {
      try {
        const res = await api.get<{ items: SymbolSuggestion[] }>(`/api/v1/market/symbols/search?q=${encodeURIComponent(q)}&limit=10`);
        setSuggestions(res.items ?? []);
      } catch {
        setSuggestions([]);
      }
    }, 180);
    return () => clearTimeout(handle);
  }, [inputSym, showSuggestions]);

  const activeUnderlying = candles?.underlying || optionChain?.underlying || symbol || 'NIFTY';
  const { getScore } = useUnderlyingScores([activeUnderlying]);

  const applySymbol = (next: string) => {
    const clean = next.trim().toUpperCase();
    setInputSym(clean);
    setShowSuggestions(false);
    onSymbolChange(clean);
  };

  const rvolSeries = (candles?.candles ?? []).slice(-45).map((c) => ({
    label: new Date(c.timeUtc).toLocaleTimeString('en-IN', {
      timeZone: 'Asia/Kolkata',
      hour: '2-digit',
      minute: '2-digit',
      hour12: false,
    }),
    rvol: c.rvol,
    squeezed: c.isSqueezed,
  }));

  const allStrikes = optionChain?.strikes ?? [];
  const atmIdx = allStrikes.findIndex((s) => s.isAtm);
  const centerIdx = atmIdx >= 0 ? atmIdx : Math.floor(allStrikes.length / 2);

  const visibleStrikes =
    strikeRange === 0 || allStrikes.length === 0
      ? allStrikes
      : allStrikes.slice(Math.max(0, centerIdx - strikeRange), Math.min(allStrikes.length, centerIdx + strikeRange + 1));

  const maxCallOiInView = Math.max(1, ...visibleStrikes.map((s) => s.call?.openInterest ?? 0));
  const maxPutOiInView = Math.max(1, ...visibleStrikes.map((s) => s.put?.openInterest ?? 0));

  const oiChartData = (() => {
    if (!optionChain?.available || allStrikes.length === 0) return [];
    const slice = allStrikes.slice(Math.max(0, centerIdx - 8), Math.min(allStrikes.length, centerIdx + 9));
    return slice.map((s) => ({
      strike: String(s.strikePrice),
      callOi: s.call?.openInterest ?? 0,
      putOi: s.put?.openInterest ?? 0,
    }));
  })();

  const renderKeyLevelsTrack = () => {
    if (!optionChain?.available || !optionChain.underlyingLastPrice) return null;
    const spot = optionChain.underlyingLastPrice;
    const sup = optionChain.maxPutOiStrike ?? spot;
    const res = optionChain.maxCallOiStrike ?? spot;
    const mp = optionChain.maxPainStrike ?? spot;
    const loBe = optionChain.lowerBreakeven ?? spot;
    const hiBe = optionChain.upperBreakeven ?? spot;
    const minVal = Math.min(sup, loBe, spot, mp) - 50;
    const maxVal = Math.max(res, hiBe, spot, mp) + 50;
    const span = Math.max(1, maxVal - minVal);
    const pos = (v: number) => `${Math.max(2, Math.min(98, ((v - minVal) / span) * 100))}%`;

    return (
      <div className="kv-item">
        <div className="kv-key">Key Option-Chain Levels & Expected Straddle Range</div>
        <div className="range-track">
          {optionChain.maxPutOiStrike && <div className="range-pin" style={{ left: pos(sup), background: 'var(--green)' }} title={`Support (Max Put OI): ${sup}`} />}
          {optionChain.lowerBreakeven && <div className="range-pin" style={{ left: pos(loBe), background: 'rgba(148,163,184,0.85)', height: 16, top: -2 }} title={`Lower Straddle BE: ${loBe}`} />}
          {optionChain.maxPainStrike && <div className="range-pin" style={{ left: pos(mp), background: 'var(--amber)' }} title={`Max Pain: ${mp}`} />}
          <div className="range-pin" style={{ left: pos(spot), background: '#fff', width: 5, height: 26, top: -7 }} title={`Spot: ${spot}`} />
          {optionChain.upperBreakeven && <div className="range-pin" style={{ left: pos(hiBe), background: 'rgba(148,163,184,0.85)', height: 16, top: -2 }} title={`Upper Straddle BE: ${hiBe}`} />}
          {optionChain.maxCallOiStrike && <div className="range-pin" style={{ left: pos(res), background: 'var(--red)' }} title={`Resistance (Max Call OI): ${res}`} />}
        </div>
        <div className="range-legend mono">
          <span className="pos">● Support (PE OI): {optionChain.maxPutOiStrike ?? '—'}</span>
          <span className="muted">BE Low: {optionChain.lowerBreakeven ?? '—'}</span>
          <span style={{ color: '#fff', fontWeight: 700 }}>● Spot: ₹{formatPrice(spot)}</span>
          <span className="warn">● Max Pain: {optionChain.maxPainStrike ?? '—'}</span>
          <span className="muted">BE High: {optionChain.upperBreakeven ?? '—'}</span>
          <span className="neg">● Resistance (CE OI): {optionChain.maxCallOiStrike ?? '—'}</span>
        </div>
      </div>
    );
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {Boolean(error) && (
        <div className="card" style={{ borderColor: 'rgba(239,68,68,0.5)', background: 'rgba(239,68,68,0.08)', display: 'flex', alignItems: 'center', gap: 8 }}>
          <AlertTriangle size={15} className="neg" />
          <span className="mono" style={{ fontSize: 12 }}>{error instanceof Error ? error.message : String(error)}</span>
        </div>
      )}

      {/* Dynamic Underlying Selector Bar */}
      <div className="card" style={{ padding: '12px 16px', display: 'flex', flexDirection: 'column', gap: 10 }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
          <form
            onSubmit={(e) => {
              e.preventDefault();
              applySymbol(inputSym);
            }}
            style={{ position: 'relative', display: 'flex', alignItems: 'center', gap: 6, flex: '1 1 320px', maxWidth: 480 }}
          >
            <div style={{ position: 'relative', flex: 1 }}>
              <Search size={13} style={{ position: 'absolute', left: 10, top: '50%', transform: 'translateY(-50%)', color: 'var(--text-muted)' }} />
              <input
                className="input mono"
                style={{ width: '100%', paddingLeft: 30, paddingRight: 28 }}
                placeholder="Enter symbol (default: NIFTY Near Future)…"
                value={inputSym}
                onFocus={() => setShowSuggestions(true)}
                onChange={(e) => {
                  setInputSym(e.target.value.toUpperCase());
                  setShowSuggestions(true);
                }}
              />
              {inputSym && (
                <button
                  type="button"
                  onClick={() => applySymbol('')}
                  title="Reset to NIFTY Near Future"
                  style={{ position: 'absolute', right: 8, top: '50%', transform: 'translateY(-50%)', background: 'none', border: 'none', color: 'var(--text-muted)', cursor: 'pointer', padding: 0 }}
                >
                  <X size={13} />
                </button>
              )}
              {showSuggestions && suggestions.length > 0 && (
                <div
                  style={{
                    position: 'absolute',
                    top: 'calc(100% + 4px)',
                    left: 0,
                    right: 0,
                    zIndex: 40,
                    background: '#0f172a',
                    border: '1px solid var(--border-default)',
                    borderRadius: 8,
                    maxHeight: 220,
                    overflowY: 'auto',
                    boxShadow: '0 10px 25px rgba(0,0,0,0.45)',
                  }}
                >
                  {suggestions.map((sg) => (
                    <button
                      key={`${sg.symbol}-${sg.tradingSymbol}`}
                      type="button"
                      onClick={() => applySymbol(sg.symbol)}
                      style={{
                        width: '100%',
                        textAlign: 'left',
                        padding: '7px 10px',
                        background: 'transparent',
                        border: 'none',
                        borderBottom: '1px solid rgba(148,163,184,0.08)',
                        color: 'var(--text-primary)',
                        cursor: 'pointer',
                        display: 'flex',
                        justifyContent: 'space-between',
                        fontSize: 12,
                      }}
                    >
                      <strong className="mono">{sg.symbol}</strong>
                      <span className="muted" style={{ fontSize: 11 }}>{sg.displayName}</span>
                    </button>
                  ))}
                </div>
              )}
            </div>
            <button type="submit" className="btn btn-sm btn-primary">Load</button>
          </form>

          <UnderlyingScoreBars score={getScore(activeUnderlying)} compact />
        </div>

        <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, alignItems: 'center' }}>
          <span className="muted" style={{ fontSize: 11 }}>Quick:</span>
          {QUICK_SYMBOLS.map((qs) => {
            const active = symbol.toUpperCase() === qs.value.toUpperCase();
            return (
              <button
                key={qs.label}
                type="button"
                className={`btn btn-sm ${active ? 'btn-primary' : ''}`}
                onClick={() => applySymbol(qs.value)}
              >
                {qs.label}
              </button>
            );
          })}
        </div>
      </div>

      {/* Candlestick Chart with Fullscreen */}
      <ExpandableCard
        title={
          <>
            <CandlestickChart size={15} className="info" />
            {candles?.tradingSymbol ?? `${activeUnderlying} Near Future`} ({timeframe})
          </>
        }
        subtitle={
          <>
            Underlying: <strong className="mono">{activeUnderlying}</strong> · Session VWAP:{' '}
            <strong className="mono info">{candles?.sessionVwap ? `₹${formatPrice(candles.sessionVwap)}` : '—'}</strong> ·
            Amber <span className="mono warn">SQ</span> dots mark Bollinger inside Keltner Squeeze bars
          </>
        }
        actions={
          <>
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
          </>
        }
      >
        {(isFullscreen) =>
          !candles || candles.candles.length === 0 ? (
            <div className="empty-state" style={{ minHeight: 280, justifyContent: 'center' }}>
              <CandlestickChart size={28} className="muted" />
              <span>{candles?.message ?? `No candle data loaded for ${activeUnderlying}.`}</span>
              <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                {timeframe !== '1d' && (
                  <button className="btn btn-sm btn-primary" onClick={() => onTimeframeChange('1d')}>
                    Switch to Daily (1d)
                  </button>
                )}
                <button className="btn btn-sm" disabled={busyAction !== null} onClick={onSync}>
                  <RefreshCw size={12} /> Sync Scrip Master &amp; Warm Up
                </button>
              </div>
            </div>
          ) : (
            <FuturesChart data={candles} showEma={showEma} showBands={showBands} showVwap={showVwap} height={isFullscreen ? 560 : 380} />
          )
        }
      </ExpandableCard>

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

      {/* Enhanced Option Chain with Key Points, Inline OI Bars & Fullscreen */}
      <ExpandableCard
        title={
          <>
            <Layers size={15} className="info" /> Option Chain & Key Levels Analytics
          </>
        }
        subtitle={
          optionChain?.available
            ? `${optionChain.underlying} · Expiry ${optionChain.expiryDate} · Spot ₹${formatPrice(optionChain.underlyingLastPrice)} · ATM ${optionChain.atmStrike}`
            : 'Polls every 60s during 09:15–15:00 IST'
        }
        actions={
          <>
            <div className="segmented">
              {[5, 10, 15, 0].map((r) => (
                <button key={r} className={`seg-btn ${strikeRange === r ? 'active' : ''}`} onClick={() => setStrikeRange(r)}>
                  {r === 0 ? 'All' : `±${r}`}
                </button>
              ))}
            </div>
            <button
              className={`btn btn-sm ${showExtendedCols ? 'btn-amber' : ''}`}
              onClick={() => setShowExtendedCols((v) => !v)}
            >
              {showExtendedCols ? 'Compact Cols' : 'Vol / Greeks / Spread'}
            </button>
            <TimestampBadge utc={optionChain?.capturedAtUtc ?? optionChain?.generatedAtUtc} nowMs={nowMs} prefix="Snapshot" staleAfterSec={180} />
          </>
        }
      >
        {(isFullscreen) => {
          const fullCols = isFullscreen || showExtendedCols;
          if (!optionChain?.available) {
            return (
              <div className="empty-state">
                <Layers size={24} className="muted" />
                <span>{optionChain?.message ?? 'No Option Chain snapshot captured yet.'}</span>
              </div>
            );
          }

          return (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
              {/* Key Points Visual Range Track */}
              {renderKeyLevelsTrack()}

              {/* Institutional Key-Point KPI Cards */}
              <div className="kv-grid">
                <div className="kv-item">
                  <div className="kv-key">Resistance (Max Call OI)</div>
                  <div className="kv-val neg">
                    {optionChain.maxCallOiStrike ?? '—'}{' '}
                    <span className="muted" style={{ fontSize: 11 }}>({formatCompactNumber(optionChain.maxCallOi)})</span>
                  </div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">Support (Max Put OI)</div>
                  <div className="kv-val pos">
                    {optionChain.maxPutOiStrike ?? '—'}{' '}
                    <span className="muted" style={{ fontSize: 11 }}>({formatCompactNumber(optionChain.maxPutOi)})</span>
                  </div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">ATM Straddle & Expected Move</div>
                  <div className="kv-val info">
                    ±₹{formatPrice(optionChain.atmStraddlePrice)}{' '}
                    <span className="muted" style={{ fontSize: 11 }}>(±{optionChain.expectedMovePct?.toFixed(2) ?? '0.00'}%)</span>
                  </div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">PCR (OI / Vol)</div>
                  <div className="kv-val" style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                    <span>{optionChain.pcrOi?.toFixed(2)} / {optionChain.pcrVolume?.toFixed(2)}</span>
                    <span className={`badge ${optionChain.pcrSentiment === 'Bullish' ? 'green' : optionChain.pcrSentiment === 'Bearish' ? 'red' : 'blue'}`}>
                      {optionChain.pcrSentiment ?? 'Neutral'}
                    </span>
                  </div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">Max Pain & Distance</div>
                  <div className="kv-val warn">
                    {optionChain.maxPainStrike ?? '—'}{' '}
                    <span className="muted" style={{ fontSize: 11 }}>
                      ({(optionChain.maxPainDistancePts ?? 0) >= 0 ? '+' : ''}{optionChain.maxPainDistancePts?.toFixed(0) ?? 0} pts)
                    </span>
                  </div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">Net OI Change (CE / PE)</div>
                  <div className="kv-val">
                    <span className={(optionChain.totalCallOiChange ?? 0) >= 0 ? 'neg' : 'pos'}>
                      {formatCompactNumber(optionChain.totalCallOiChange)}
                    </span>{' '}
                    /{' '}
                    <span className={(optionChain.totalPutOiChange ?? 0) >= 0 ? 'pos' : 'neg'}>
                      {formatCompactNumber(optionChain.totalPutOiChange)}
                    </span>
                  </div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">ATM IV & 15m Catalyst (CE)</div>
                  <div className="kv-val" style={{ fontSize: 11.5, fontFamily: 'var(--font-sans)' }}>
                    <strong className="mono">{optionChain.atmIv?.toFixed(2)}%</strong> ·{' '}
                    <span className={`badge ${optionChain.oiCatalystCe?.isCatalystPresent ? 'green' : ''}`}>
                      {optionChain.oiCatalystCe?.isCatalystPresent ? 'CE CATALYST' : 'NO CE'}
                    </span>
                  </div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">15m OI Catalyst (PE)</div>
                  <div className="kv-val" style={{ fontSize: 11.5, fontFamily: 'var(--font-sans)' }}>
                    <span className={`badge ${optionChain.oiCatalystPe?.isCatalystPresent ? 'green' : ''}`}>
                      {optionChain.oiCatalystPe?.isCatalystPresent ? 'PE CATALYST' : 'NONE'}
                    </span>{' '}
                    {optionChain.oiCatalystPe?.reason}
                  </div>
                </div>
              </div>

              {/* OI Bar Chart */}
              {oiChartData.length > 0 && (
                <div style={{ width: '100%', height: isFullscreen ? 260 : 210 }}>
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

              {/* Option Chain Table with Inline OI Intensity Bars & Key Badges */}
              <div className="table-wrap" style={isFullscreen ? {} : { maxHeight: 460, overflowY: 'auto' }}>
                <table className="data-table">
                  <thead>
                    <tr>
                      <th className="num">CE OI (Bar)</th>
                      <th className="num">CE Chg</th>
                      {fullCols && <th className="num">CE Vol</th>}
                      <th className="num">CE IV</th>
                      {fullCols && <th className="num">CE Θ</th>}
                      <th className="num">CE Δ</th>
                      {fullCols && <th className="num">CE Sprd</th>}
                      <th className="num">CE LTP</th>
                      <th className="center">Strike</th>
                      <th className="num">PE LTP</th>
                      {fullCols && <th className="num">PE Sprd</th>}
                      <th className="num">PE Δ</th>
                      {fullCols && <th className="num">PE Θ</th>}
                      <th className="num">PE IV</th>
                      {fullCols && <th className="num">PE Vol</th>}
                      <th className="num">PE Chg</th>
                      <th className="num">PE OI (Bar)</th>
                    </tr>
                  </thead>
                  <tbody>
                    {visibleStrikes.map((row) => {
                      const ceOiPct = row.call ? Math.min(100, (row.call.openInterest / maxCallOiInView) * 100) : 0;
                      const peOiPct = row.put ? Math.min(100, (row.put.openInterest / maxPutOiInView) * 100) : 0;
                      const isRes = optionChain.maxCallOiStrike === row.strikePrice;
                      const isSup = optionChain.maxPutOiStrike === row.strikePrice;
                      const isMp = optionChain.maxPainStrike === row.strikePrice;

                      return (
                        <tr
                          key={row.strikePrice}
                          className={`${row.isAtm ? 'atm-row' : ''} ${isMp ? 'maxpain-row' : ''}`}
                        >
                          <td className="num mono oi-cell">
                            <span className="oi-bar-bg call" style={{ width: `${ceOiPct}%` }} />
                            <span className="oi-cell-text">{row.call ? formatCompactNumber(row.call.openInterest) : '—'}</span>
                          </td>
                          <td className={`num mono ${(row.call?.oiChange ?? 0) >= 0 ? 'pos' : 'neg'}`}>
                            {row.call ? formatCompactNumber(row.call.oiChange) : '—'}
                          </td>
                          {fullCols && <td className="num mono muted">{row.call ? formatCompactNumber(row.call.volume) : '—'}</td>}
                          <td className="num mono">{row.call ? `${row.call.impliedVolatility.toFixed(1)}%` : '—'}</td>
                          {fullCols && <td className="num mono muted">{row.call?.greeks ? row.call.greeks.theta.toFixed(1) : '—'}</td>}
                          <td className="num mono">{row.call?.greeks ? row.call.greeks.delta.toFixed(2) : '—'}</td>
                          {fullCols && <td className="num mono muted">{row.call ? `${row.call.bidAskSpreadPct.toFixed(2)}%` : '—'}</td>}
                          <td className="num mono" style={{ color: 'var(--text-primary)', fontWeight: 600 }}>
                            {row.call ? `₹${row.call.lastPrice.toFixed(2)}` : '—'}
                          </td>
                          <td className="center mono strike-cell" style={{ fontWeight: 700, whiteSpace: 'nowrap', color: row.isAtm ? 'var(--blue)' : 'var(--text-primary)' }}>
                            {row.strikePrice}
                            {row.isAtm && ' ★'}
                            {isRes && <span className="strike-badge res" title="Max Call OI (Resistance)">R</span>}
                            {isSup && <span className="strike-badge sup" title="Max Put OI (Support)">S</span>}
                            {isMp && <span className="strike-badge mp" title="Max Pain">MP</span>}
                          </td>
                          <td className="num mono" style={{ color: 'var(--text-primary)', fontWeight: 600 }}>
                            {row.put ? `₹${row.put.lastPrice.toFixed(2)}` : '—'}
                          </td>
                          {fullCols && <td className="num mono muted">{row.put ? `${row.put.bidAskSpreadPct.toFixed(2)}%` : '—'}</td>}
                          <td className="num mono">{row.put?.greeks ? row.put.greeks.delta.toFixed(2) : '—'}</td>
                          {fullCols && <td className="num mono muted">{row.put?.greeks ? row.put.greeks.theta.toFixed(1) : '—'}</td>}
                          <td className="num mono">{row.put ? `${row.put.impliedVolatility.toFixed(1)}%` : '—'}</td>
                          {fullCols && <td className="num mono muted">{row.put ? formatCompactNumber(row.put.volume) : '—'}</td>}
                          <td className={`num mono ${(row.put?.oiChange ?? 0) >= 0 ? 'pos' : 'neg'}`}>
                            {row.put ? formatCompactNumber(row.put.oiChange) : '—'}
                          </td>
                          <td className="num mono oi-cell">
                            <span className="oi-bar-bg put" style={{ width: `${peOiPct}%` }} />
                            <span className="oi-cell-text">{row.put ? formatCompactNumber(row.put.openInterest) : '—'}</span>
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            </div>
          );
        }}
      </ExpandableCard>
    </div>
  );
};
