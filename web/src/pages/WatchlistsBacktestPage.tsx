import React, { useState } from 'react';
import { Calculator, Play, Plus, Trash2, Trophy } from 'lucide-react';
import { Bar, BarChart, Cell, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import type { BacktestRunSummary, RiskAssessment, WatchlistDto, WatchlistItemDto } from '../typesUniversal';
import { formatInr, formatIstDateTime } from '../lib/format';
import { TimestampBadge } from '../components/Infographics';

interface Props {
  watchlists: WatchlistDto[];
  perfItems: WatchlistItemDto[];
  byScanner: Array<{ scannerId: string; count: number; winners: number; avgReturnPct: number }>;
  backtests: BacktestRunSummary[];
  nowMs: number;
  onCreateWatchlist: (name: string, desc: string) => void;
  onDeleteItem: (watchlistId: string, itemId: string) => void;
  onRunBacktest: (scannerId: string, symbol: string, days: number) => void;
  onRiskCheck: (entry: number, stopPts: number, lots: number) => Promise<RiskAssessment | null>;
}

export const WatchlistsBacktestPage: React.FC<Props> = ({
  watchlists,
  perfItems,
  byScanner,
  backtests,
  nowMs,
  onCreateWatchlist,
  onDeleteItem,
  onRunBacktest,
  onRiskCheck,
}) => {
  const [wlName, setWlName] = useState('');
  const [btScanner, setBtScanner] = useState('NSE_EOD');
  const [btSymbol, setBtSymbol] = useState('NIFTY');
  const [btDays, setBtDays] = useState(180);

  const [rcEntry, setRcEntry] = useState(120);
  const [rcStop, setRcStop] = useState(20);
  const [rcLots, setRcLots] = useState(1);
  const [rcResult, setRcResult] = useState<RiskAssessment | null>(null);

  const runCalc = async () => {
    const res = await onRiskCheck(rcEntry, rcStop, rcLots);
    setRcResult(res);
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {/* Top row: Unified Risk Calculator + Scanner Accuracy Chart */}
      <div className="grid-12">
        <div className="card span-5">
          <div className="card-header">
            <div>
              <h2 className="card-title"><Calculator size={14} className="info" /> Unified Central Risk Calculator</h2>
              <div className="card-subtitle">Uses live instrument-master lot size + shared RiskOptions</div>
            </div>
          </div>
          <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1fr', gap: 8 }}>
            <label style={{ fontSize: 11, color: 'var(--text-muted)' }}>Premium (₹)<input className="input" type="number" value={rcEntry} onChange={(e) => setRcEntry(Number(e.target.value))} /></label>
            <label style={{ fontSize: 11, color: 'var(--text-muted)' }}>Stop Pts<input className="input" type="number" value={rcStop} onChange={(e) => setRcStop(Number(e.target.value))} /></label>
            <label style={{ fontSize: 11, color: 'var(--text-muted)' }}>Lots<input className="input" type="number" min={1} value={rcLots} onChange={(e) => setRcLots(Number(e.target.value))} /></label>
          </div>
          <button className="btn btn-primary btn-sm" style={{ marginTop: 10 }} onClick={runCalc}>Evaluate Risk</button>
          {rcResult && (
            <div className="kv-item" style={{ marginTop: 10 }}>
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <span className={`badge ${rcResult.decision === 'CONFIRMED_TRADE_CANDIDATE' ? 'green' : 'red'}`}>{rcResult.decision}</span>
                <span className="mono">LotSize: {rcResult.lotSize}</span>
              </div>
              <div className="kv-grid" style={{ marginTop: 8, gridTemplateColumns: '1fr 1fr' }}>
                <div><span className="muted">Gross Risk:</span> <strong className="mono">{formatInr(rcResult.grossRiskInr)}</strong></div>
                <div><span className="muted">Charges+Slip:</span> <strong className="mono">{formatInr(rcResult.estimatedChargesInr + rcResult.estimatedSlippageInr)}</strong></div>
                <div><span className="muted">Total Risk:</span> <strong className="mono">{formatInr(rcResult.totalRiskInr)}</strong></div>
                <div><span className="muted">Max Cap:</span> <strong className="mono">{formatInr(rcResult.maxAllowedLossInr)}</strong></div>
              </div>
              {rcResult.rejectionReasons.length > 0 && <div className="neg" style={{ fontSize: 11.5, marginTop: 6 }}>{rcResult.rejectionReasons.join(' ')}</div>}
            </div>
          )}
        </div>

        <div className="card span-7">
          <div className="card-header">
            <div>
              <h2 className="card-title"><Trophy size={14} className="pos" /> Scanner Accuracy (Avg Direction-Adjusted Return %)</h2>
              <div className="card-subtitle">Across {perfItems.length} tracked watchlist recommendations</div>
            </div>
            <TimestampBadge utc={new Date(nowMs).toISOString()} nowMs={nowMs} />
          </div>
          {byScanner.length === 0 ? (
            <div className="empty-state">Add scanner candidates to a watchlist to start tracking live accuracy & NIFTY-relative performance.</div>
          ) : (
            <div style={{ width: '100%', height: 210 }}>
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={byScanner}>
                  <XAxis dataKey="scannerId" stroke="#64748b" fontSize={11} />
                  <YAxis stroke="#64748b" fontSize={11} unit="%" />
                  <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                  <Bar dataKey="avgReturnPct" radius={[5, 5, 0, 0]}>
                    {byScanner.map((s) => <Cell key={s.scannerId} fill={s.avgReturnPct >= 0 ? '#10b981' : '#ef4444'} />)}
                  </Bar>
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>
      </div>

      {/* Watchlists */}
      <div className="card">
        <div className="card-header" style={{ flexWrap: 'wrap' }}>
          <div>
            <h2 className="card-title">Watchlists ({watchlists.length}) & Tracked Items ({perfItems.length})</h2>
            <div className="card-subtitle">Every recommendation kept in ledger including losers and invalidated setups</div>
          </div>
          <div style={{ display: 'flex', gap: 8 }}>
            <input className="input" style={{ width: 220 }} placeholder="New watchlist name" value={wlName} onChange={(e) => setWlName(e.target.value)} />
            <button
              className="btn btn-primary btn-sm"
              disabled={!wlName.trim()}
              onClick={() => { onCreateWatchlist(wlName.trim(), 'Created from dashboard'); setWlName(''); }}
            >
              <Plus size={13} /> Create
            </button>
          </div>
        </div>
        {perfItems.length === 0 ? (
          <div className="empty-state">No watchlist items yet. Create a watchlist above and click "Track" inside any scanner candidate modal.</div>
        ) : (
          <div className="table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Symbol</th>
                  <th>Scanner</th>
                  <th>Dir</th>
                  <th className="num">Ref → Curr</th>
                  <th className="num">Return %</th>
                  <th className="num">Score</th>
                  <th>Added (IST)</th>
                  <th className="center">Remove</th>
                </tr>
              </thead>
              <tbody>
                {perfItems.map((item) => (
                  <tr key={item.itemId}>
                    <td className="mono" style={{ color: 'var(--text-primary)' }}>{item.symbol}</td>
                    <td><span className="badge blue">{item.scannerId}</span></td>
                    <td><span className={`badge ${item.direction.includes('SHORT') ? 'red' : 'green'}`}>{item.direction}</span></td>
                    <td className="num mono">₹{item.referencePrice.toFixed(2)} → {item.currentPrice !== null ? `₹${item.currentPrice.toFixed(2)}` : '—'}</td>
                    <td className={`num mono ${(item.returnPct ?? 0) >= 0 ? 'pos' : 'neg'}`}>{item.returnPct !== null ? `${item.returnPct >= 0 ? '+' : ''}${item.returnPct.toFixed(2)}%` : '—'}</td>
                    <td className="num mono">{item.latestScore?.toFixed(0) ?? '—'}</td>
                    <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(item.firstRecommendedAtUtc)}</td>
                    <td className="center">
                      <button className="btn btn-sm btn-danger" onClick={() => onDeleteItem(item.watchlistId, item.itemId)}><Trash2 size={12} /></button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {/* Backtesting */}
      <div className="card">
        <div className="card-header" style={{ flexWrap: 'wrap' }}>
          <div>
            <h2 className="card-title">Historical Backtester (Zero Look-Ahead Bias)</h2>
            <div className="card-subtitle">Uses real historical provider candles with brokerage/cost assumptions</div>
          </div>
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
            <select className="input" style={{ width: 150 }} value={btScanner} onChange={(e) => setBtScanner(e.target.value)}>
              <option value="NSE_EOD">NSE_EOD</option>
              <option value="RECOVERY_52W">RECOVERY_52W</option>
              <option value="BREAKOUT_MOMENTUM">BREAKOUT_MOMENTUM</option>
            </select>
            <input className="input" style={{ width: 110 }} value={btSymbol} onChange={(e) => setBtSymbol(e.target.value.toUpperCase())} placeholder="Symbol" />
            <input className="input" style={{ width: 90 }} type="number" value={btDays} onChange={(e) => setBtDays(Number(e.target.value))} />
            <button className="btn btn-amber btn-sm" onClick={() => onRunBacktest(btScanner, btSymbol, btDays)}>
              <Play size={12} /> Run Backtest
            </button>
          </div>
        </div>
        {backtests.length === 0 ? (
          <div className="empty-state">No backtest runs saved yet.</div>
        ) : (
          <div className="table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Scanner</th>
                  <th>Symbol</th>
                  <th>Range</th>
                  <th className="num">Trades (W/L)</th>
                  <th className="num">Win Rate</th>
                  <th className="num">PF</th>
                  <th className="num">Max DD</th>
                  <th className="num">Net P&L</th>
                  <th>Run (IST)</th>
                </tr>
              </thead>
              <tbody>
                {backtests.map((b) => (
                  <tr key={b.backtestId}>
                    <td className="mono">{b.scannerId}</td>
                    <td className="mono" style={{ color: 'var(--text-primary)' }}>{b.symbol}</td>
                    <td className="mono" style={{ fontSize: 11 }}>{b.fromDate} → {b.toDate}</td>
                    <td className="num mono">{b.totalTrades} ({b.wins}/{b.losses})</td>
                    <td className="num mono">{b.winRatePct.toFixed(1)}%</td>
                    <td className="num mono">{b.profitFactor.toFixed(2)}</td>
                    <td className="num mono neg">{formatInr(b.maxDrawdownInr)}</td>
                    <td className={`num mono ${b.totalNetPnlInr >= 0 ? 'pos' : 'neg'}`}>{formatInr(b.totalNetPnlInr, true)}</td>
                    <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(b.executedAtUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
};
