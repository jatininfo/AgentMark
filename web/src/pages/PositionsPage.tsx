import React, { useState } from 'react';
import { Maximize2, Minimize2, Save, Square, TrendingDown, TrendingUp } from 'lucide-react';
import {
  Bar,
  CartesianGrid,
  Cell,
  ComposedChart,
  Line,
  ReferenceLine,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { OpenPosition, OverviewResponse, PositionsResponse } from '../types';
import { formatInr, formatIstDateTime, formatPct, formatPrice } from '../lib/format';
import { PriceRangeLadder, RadialGauge, TimestampBadge } from '../components/Infographics';
import { ExpandableCard } from '../components/ExpandableCard';
import { UnderlyingScoreBars } from '../components/UnderlyingScoreBars';
import { useUnderlyingScores } from '../hooks/useUnderlyingScores';

interface Props {
  data?: PositionsResponse;
  overview?: OverviewResponse;
  nowMs: number;
  busyAction: string | null;
  onSquareOff: () => void;
  onSquareOffPosition: (positionId: string) => void;
  onUpdateProtection: (positionId: string, stopLoss: number, target: number) => Promise<void>;
  onNavigate?: (tab: string) => void;
}

const ProtectionEditor: React.FC<{
  position: OpenPosition;
  busy: boolean;
  onSave: (stopLoss: number, target: number) => Promise<void>;
}> = ({ position, busy, onSave }) => {
  const [stopLoss, setStopLoss] = useState(String(position.hardSlPrice));
  const [target, setTarget] = useState(String(position.target1Price));

  return (
    <div style={{ display: 'flex', alignItems: 'end', gap: 8, flexWrap: 'wrap' }}>
      <label className="kv-item" style={{ minWidth: 130 }}>
        <span className="kv-key">Override SL</span>
        <input className="input mono" type="number" step="0.05" value={stopLoss} onChange={(e) => setStopLoss(e.target.value)} />
      </label>
      <label className="kv-item" style={{ minWidth: 130 }}>
        <span className="kv-key">Override Target</span>
        <input className="input mono" type="number" step="0.05" value={target} onChange={(e) => setTarget(e.target.value)} />
      </label>
      <button
        className="btn btn-sm btn-primary"
        disabled={busy || !Number(stopLoss) || !Number(target)}
        onClick={() => onSave(Number(stopLoss), Number(target))}
      >
        <Save size={12} /> Update Levels
      </button>
    </div>
  );
};

export const PositionsPage: React.FC<Props> = ({ data, overview, nowMs, busyAction, onSquareOff, onSquareOffPosition, onUpdateProtection, onNavigate }) => {
  const [openFullscreen, setOpenFullscreen] = useState(false);
  const [analyticsFullscreen, setAnalyticsFullscreen] = useState<'chart' | 'summary' | null>(null);
  const open = data?.openPositions ?? [];
  const closed = data?.closedPositions ?? [];
  const stats = data?.stats;
  const maxAvg = Math.max(1, Math.abs(stats?.avgWinInr ?? 0), Math.abs(stats?.avgLossInr ?? 0));
  const { getScore } = useUnderlyingScores([
    ...open.map((p) => p.underlying || p.tradingSymbol),
    ...closed.slice(0, 30).map((p) => p.underlying || p.tradingSymbol),
  ]);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {data?.dbError && <div className="banner warn">PostgreSQL unavailable: {data.dbError}</div>}

      {/* Open Positions */}
      <div className={`card ${openFullscreen ? 'card-fullscreen' : ''}`}>
        <div className="card-header" style={{ flexWrap: 'wrap' }}>
          <div>
            <h2 className="card-title">
              <TrendingUp size={14} className="pos" /> Open Positions ({open.length})
            </h2>
            <div className="card-subtitle">
              Total Unrealized MTM:{' '}
              <strong className={`mono ${(data?.totalUnrealizedPnlInr ?? 0) >= 0 ? 'pos' : 'neg'}`}>
                {formatInr(data?.totalUnrealizedPnlInr ?? 0, true)}
              </strong>
              {' · '}Trade P&amp;L:{' '}
              <strong className={`mono ${(data?.totalOpenTradePnlInr ?? 0) >= 0 ? 'pos' : 'neg'}`}>
                {formatInr(data?.totalOpenTradePnlInr ?? 0, true)}
              </strong>
            </div>
          </div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
            <TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} prefix="MTM" />
            <button type="button" className="btn btn-sm fullscreen-btn" onClick={() => setOpenFullscreen((value) => !value)}>
              {openFullscreen ? <Minimize2 size={13} /> : <Maximize2 size={13} />}
              {openFullscreen ? 'Exit' : 'Full Screen'}
            </button>
            <button
              className="btn btn-amber btn-sm"
              disabled={open.length === 0 || busyAction !== null}
              onClick={onSquareOff}
            >
              <Square size={12} /> Square Off All
            </button>
          </div>
        </div>

        {open.length === 0 ? (
          <div className="empty-state" style={{ gap: 10 }}>
            <TrendingUp size={24} className="muted" />
            <span style={{ fontWeight: 600, color: 'var(--text-primary)' }}>No open positions right now.</span>
            <span style={{ fontSize: 12, maxWidth: 660 }}>
              In <strong>PAPER</strong> mode, approved/auto trades execute locally only (never sent to broker) and track full MTM, realized P&L &amp; trade statistics. In <strong>LIVE</strong> mode, trades execute on DhanHQ after approval.
            </span>
            {overview && (
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, justifyContent: 'center', marginTop: 4 }}>
                <span className={`badge ${overview.executionMode === 'LIVE' ? 'red' : 'blue'}`}>Mode: {overview.executionMode}</span>
                {overview.pipelineDiagnostics && (
                  <>
                    <span className={`badge ${overview.pipelineDiagnostics.autoExecuteInPaperMode ? 'green' : ''}`}>
                      Auto Paper: {overview.pipelineDiagnostics.autoExecuteInPaperMode ? 'ON' : 'OFF'}
                    </span>
                    <span className={`badge ${overview.pipelineDiagnostics.autoExecuteInLiveMode ? 'red' : ''}`}>
                      Auto Live: {overview.pipelineDiagnostics.autoExecuteInLiveMode ? 'ON' : 'OFF'}
                    </span>
                    <span className="badge amber">Pending Approvals: {overview.activity.pendingProposalsCount}</span>
                    <span className={`badge ${overview.pipelineDiagnostics.warmupBars >= overview.pipelineDiagnostics.minWarmupBars ? 'green' : 'amber'}`}>
                      5m Bars: {overview.pipelineDiagnostics.warmupBars}/{overview.pipelineDiagnostics.minWarmupBars}
                    </span>
                    <span className={`badge ${overview.pipelineDiagnostics.optionChainSnapshots >= 2 ? 'green' : 'amber'}`}>
                      OI Snapshots: {overview.pipelineDiagnostics.optionChainSnapshots}/2
                    </span>
                  </>
                )}
              </div>
            )}
            <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 4 }}>
              {onNavigate && <button className="btn btn-sm" onClick={() => onNavigate('proposals')}>Open Approvals (HITL)</button>}
              {onNavigate && <button className="btn btn-sm" onClick={() => onNavigate('orders')}>View Signal Gate Logs</button>}
              {onNavigate && <button className="btn btn-sm" onClick={() => onNavigate('health')}>Execution Settings</button>}
            </div>
          </div>
        ) : (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            {open.map((p) => (
              <div
                key={p.positionId}
                style={{
                  padding: 14,
                  borderRadius: 12,
                  background: 'var(--bg-subtle)',
                  border: '1px solid var(--border-default)',
                  display: 'flex',
                  flexDirection: 'column',
                  gap: 12,
                }}
              >
                  <div style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: 10 }}>
                    <div>
                      <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
                        <span className="mono" style={{ fontWeight: 700, fontSize: 15, color: 'var(--text-primary)' }}>
                          {p.tradingSymbol}
                        </span>
                        <span className={`badge ${p.direction === 'LongCE' ? 'green' : 'red'}`}>{p.direction}</span>
                        {p.executionMode && (
                          <span className={`badge ${p.executionMode === 'LIVE' ? 'red' : 'blue'}`}>{p.executionMode}</span>
                        )}
                        {p.strategyName && <span className="badge">{p.strategyName}</span>}
                        {p.isBreakevenMoved && <span className="badge blue">SL @ BE</span>}
                        {p.isTarget1Hit && <span className="badge green">T1 HIT</span>}
                        {p.hasLiveLtp ? (
                          <span className={`badge ${(p.ltpAgeSeconds ?? 0) > 30 ? 'amber' : 'green'}`}>
                            LIVE · {p.ltpAgeSeconds !== null && p.ltpAgeSeconds !== undefined ? `${Math.round(p.ltpAgeSeconds)}s ago` : 'now'}
                          </span>
                        ) : (
                          <span className="badge amber">WAITING LIVE TICK</span>
                        )}
                      </div>
                      <div style={{ fontSize: 11.5, color: 'var(--text-muted)', marginTop: 3 }}>
                        Qty {p.remainingQuantity}/{p.initialQuantity} ({p.lotsRemaining} lots)
                        {' · '}Futures SL ₹{formatPrice(p.structuralSlFutures)}
                        {p.maxRiskInr ? ` · Max Risk ${formatInr(p.maxRiskInr)}` : ''}
                        {' · '}Opened {formatIstDateTime(p.openedAtUtc)}
                      </div>
                      <div className="mono" style={{ fontSize: 11, color: 'var(--text-secondary)', marginTop: 3 }}>
                        MFE: <span className="pos">{(p.maxFavorableExcursionPct ?? 0) >= 0 ? '+' : ''}{(p.maxFavorableExcursionPct ?? 0).toFixed(2)}%</span>
                        {' · '}MAE: <span className="neg">{(p.maxAdverseExcursionPct ?? 0).toFixed(2)}%</span>
                        {p.brokerHardSlOrderId ? ` · SL Ord: ${p.brokerHardSlOrderId}` : ''}
                      </div>
                      <div style={{ marginTop: 6 }}>
                        <UnderlyingScoreBars score={getScore(p.underlying || p.tradingSymbol)} compact />
                      </div>
                    </div>
                    <div style={{ textAlign: 'right' }}>
                      <div className={`mono ${p.unrealizedPnlInr >= 0 ? 'pos' : 'neg'}`} style={{ fontSize: 20, fontWeight: 700 }}>
                        {formatInr(p.unrealizedPnlInr, true)}
                      </div>
                      <div className={`mono ${p.returnPct >= 0 ? 'pos' : 'neg'}`} style={{ fontSize: 11.5 }}>
                        {formatPct(p.returnPct, true)} (Entry ₹{p.entryPrice.toFixed(2)} → LTP ₹{p.currentLtp.toFixed(2)})
                      </div>
                      {p.realizedPnlInr !== 0 && (
                        <div className="mono muted" style={{ fontSize: 10.5 }}>
                          Partial booked: {formatInr(p.realizedPnlInr, true)}
                        </div>
                      )}
                      <button
                        className="btn btn-amber btn-sm"
                        style={{ marginTop: 8 }}
                        disabled={busyAction !== null}
                        onClick={() => onSquareOffPosition(p.positionId)}
                      >
                        <Square size={12} /> Square Off
                      </button>
                    </div>
                  </div>

                <PriceRangeLadder sl={p.hardSlPrice} entry={p.entryPrice} target={p.target1Price} current={p.currentLtp} />

                <div style={{ display: 'flex', justifyContent: 'space-between', gap: 12, flexWrap: 'wrap', alignItems: 'center' }}>
                  <div className="mono" style={{ fontSize: 12 }}>
                    Trade P&amp;L: <strong className={p.tradePnlInr >= 0 ? 'pos' : 'neg'}>{formatInr(p.tradePnlInr, true)}</strong>
                    {' · '}Unrealized: <strong className={p.unrealizedPnlInr >= 0 ? 'pos' : 'neg'}>{formatInr(p.unrealizedPnlInr, true)}</strong>
                    {p.realizedPnlInr !== 0 && ` · Realized: ${formatInr(p.realizedPnlInr, true)}`}
                  </div>
                  <ProtectionEditor
                    position={p}
                    busy={busyAction === `protection:${p.positionId}`}
                    onSave={(stopLoss, target) => onUpdateProtection(p.positionId, stopLoss, target)}
                  />
                </div>

                <div>
                  <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 11, marginBottom: 4 }}>
                    <span className="muted">Adaptive Time-Stop Progress</span>
                    <span className="mono">{p.elapsedMinutes.toFixed(1)}m / {p.timeStopMinutes}m ({p.timeStopProgressPct.toFixed(0)}%)</span>
                  </div>
                  <div className="meter-bar">
                    <div
                      className="meter-fill"
                      style={{
                        width: `${Math.min(100, p.timeStopProgressPct)}%`,
                        background: p.timeStopProgressPct >= 85 ? 'var(--red)' : p.timeStopProgressPct >= 60 ? 'var(--amber)' : 'var(--blue)',
                      }}
                    />
                  </div>
                </div>
              </div>
            ))}
          </div>
        )}
      </div>

      {/* Analytics Row */}
      <div className="grid-12">
        <div className={`card span-8 ${analyticsFullscreen === 'chart' ? 'card-fullscreen' : ''}`}>
          <div className="card-header">
            <div>
              <h2 className="card-title">Daily Realized P&L & Cumulative Equity Curve</h2>
              <div className="card-subtitle">Bars = daily P&L (₹), Line = cumulative realized P&L (₹)</div>
            </div>
            <TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} />
            <button type="button" className="btn btn-sm fullscreen-btn" onClick={() => setAnalyticsFullscreen(analyticsFullscreen === 'chart' ? null : 'chart')}>
              {analyticsFullscreen === 'chart' ? <Minimize2 size={13} /> : <Maximize2 size={13} />}
              {analyticsFullscreen === 'chart' ? 'Exit' : 'Full Screen'}
            </button>
          </div>
          {!stats || stats.dailyPnlSeries.length === 0 ? (
            <div className="empty-state" style={{ height: 250, justifyContent: 'center' }}>
              <TrendingDown size={22} className="muted" />
              <span>No closed trades yet to plot the equity curve.</span>
            </div>
          ) : (
            <div style={{ width: '100%', height: 260 }}>
              <ResponsiveContainer width="100%" height="100%">
                <ComposedChart data={stats.dailyPnlSeries}>
                  <CartesianGrid stroke="rgba(148,163,184,0.08)" strokeDasharray="3 3" />
                  <XAxis dataKey="dateIst" stroke="#64748b" fontSize={11} />
                  <YAxis stroke="#64748b" fontSize={11} />
                  <ReferenceLine y={0} stroke="#475569" />
                  <Tooltip
                    contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }}
                    formatter={(val) => formatInr(Number(val ?? 0), true)}
                  />
                  <Bar dataKey="realizedPnlInr" name="Daily P&L" radius={[4, 4, 0, 0]}>
                    {stats.dailyPnlSeries.map((d) => (
                      <Cell key={d.dateIst} fill={d.realizedPnlInr >= 0 ? '#10b981' : '#ef4444'} />
                    ))}
                  </Bar>
                  <Line type="monotone" dataKey="cumulativePnlInr" name="Cumulative" stroke="#38bdf8" strokeWidth={2} dot={{ r: 3 }} />
                </ComposedChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>

        <div className={`card span-4 ${analyticsFullscreen === 'summary' ? 'card-fullscreen' : ''}`} style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
          <div className="card-header" style={{ marginBottom: 0 }}>
            <div>
              <h2 className="card-title">Performance Summary</h2>
              <div className="card-subtitle">Across {stats?.totalTrades ?? 0} closed trades</div>
            </div>
            <button type="button" className="btn btn-sm fullscreen-btn" onClick={() => setAnalyticsFullscreen(analyticsFullscreen === 'summary' ? null : 'summary')}>
              {analyticsFullscreen === 'summary' ? <Minimize2 size={13} /> : <Maximize2 size={13} />}
              {analyticsFullscreen === 'summary' ? 'Exit' : 'Full Screen'}
            </button>
          </div>
          <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-around', gap: 12 }}>
            <RadialGauge
              value={stats?.winRatePct ?? 0}
              max={100}
              color={(stats?.winRatePct ?? 0) >= 50 ? 'var(--green)' : 'var(--amber)'}
              centerLabel={stats && stats.totalTrades > 0 ? `${stats.winRatePct.toFixed(0)}%` : '—'}
              subLabel="Win Rate"
            />
            <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
              <div>
                <div className="kv-key">Profit Factor</div>
                <div className="mono" style={{ fontSize: 20, fontWeight: 700 }}>{stats?.totalTrades ? stats.profitFactor.toFixed(2) : '—'}</div>
              </div>
              <div>
                <div className="kv-key">W / L Count</div>
                <div className="mono" style={{ fontSize: 13 }}>
                  <span className="pos">{stats?.wins ?? 0}W</span> / <span className="neg">{stats?.losses ?? 0}L</span>
                </div>
              </div>
            </div>
          </div>
          <div>
            <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 11, marginBottom: 4 }}>
              <span className="pos">Avg Win: {formatInr(stats?.avgWinInr ?? 0)}</span>
              <span className="mono muted">Best: {formatInr(stats?.bestTradeInr ?? 0, true)}</span>
            </div>
            <div className="meter-bar">
              <div className="meter-fill" style={{ width: `${(Math.abs(stats?.avgWinInr ?? 0) / maxAvg) * 100}%`, background: 'var(--green)' }} />
            </div>
          </div>
          <div>
            <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 11, marginBottom: 4 }}>
              <span className="neg">Avg Loss: {formatInr(stats?.avgLossInr ?? 0)}</span>
              <span className="mono muted">Worst: {formatInr(stats?.worstTradeInr ?? 0, true)}</span>
            </div>
            <div className="meter-bar">
              <div className="meter-fill" style={{ width: `${(Math.abs(stats?.avgLossInr ?? 0) / maxAvg) * 100}%`, background: 'var(--red)' }} />
            </div>
          </div>
        </div>
      </div>

      {/* Closed Positions Table */}
      <ExpandableCard
        title={`Closed Positions History (${closed.length})`}
        subtitle="Complete trade log with exit reasons, duration & IST timestamps"
        actions={<TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} />}
      >
        {() =>
          closed.length === 0 ? (
            <div className="empty-state">No closed positions recorded yet.</div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Symbol</th>
                    <th>Strategy</th>
                    <th>Mode</th>
                    <th>Dir</th>
                    <th className="num">Qty</th>
                    <th className="num">Entry → Exit</th>
                    <th className="num">Realized P&amp;L</th>
                    <th className="num">MFE / MAE</th>
                    <th>Exit Reason</th>
                    <th className="num">Duration</th>
                    <th>Opened (IST)</th>
                    <th>Closed (IST)</th>
                  </tr>
                </thead>
                <tbody>
                  {closed.map((p) => (
                    <tr key={p.positionId}>
                      <td className="mono" style={{ color: 'var(--text-primary)' }}>{p.tradingSymbol}</td>
                      <td><span className="badge">{p.strategyName ?? 'VSqueeze'}</span></td>
                      <td><span className={`badge ${p.executionMode === 'LIVE' ? 'red' : 'blue'}`}>{p.executionMode ?? 'PAPER'}</span></td>
                      <td><span className={`badge ${p.direction === 'LongCE' ? 'green' : 'red'}`}>{p.direction === 'LongCE' ? 'CE' : 'PE'}</span></td>
                      <td className="num mono">{p.initialQuantity}</td>
                      <td className="num mono">₹{p.entryPrice.toFixed(2)} → {p.exitPrice !== null ? `₹${p.exitPrice.toFixed(2)}` : '—'}</td>
                      <td className={`num mono ${p.realizedPnlInr >= 0 ? 'pos' : 'neg'}`} style={{ fontWeight: 600 }}>
                        {formatInr(p.realizedPnlInr, true)}
                      </td>
                      <td className="num mono" style={{ fontSize: 11 }}>
                        <span className="pos">+{(p.maxFavorableExcursionPct ?? 0).toFixed(1)}%</span> / <span className="neg">{(p.maxAdverseExcursionPct ?? 0).toFixed(1)}%</span>
                      </td>
                      <td><span className="badge">{p.exitReason}</span></td>
                      <td className="num mono">{p.durationMinutes !== null ? `${p.durationMinutes.toFixed(1)}m` : '—'}</td>
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(p.openedAtUtc)}</td>
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(p.closedAtUtc)}</td>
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
