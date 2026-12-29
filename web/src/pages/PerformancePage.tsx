import React, { useMemo, useState } from 'react';
import { Award, Filter, Layers, TrendingDown, TrendingUp } from 'lucide-react';
import {
  Bar,
  BarChart,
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
import type { BucketPerformanceItem, PerformanceResponse } from '../types';
import { formatInr, formatIstDateTime, formatPct } from '../lib/format';
import { ExpandableCard } from '../components/ExpandableCard';
import { TimestampBadge } from '../components/Infographics';

interface Props {
  data?: PerformanceResponse;
  nowMs: number;
  strategyFilter: string;
  modeFilter: string;
  onStrategyFilterChange: (s: string) => void;
  onModeFilterChange: (m: string) => void;
}

const OUTCOME_BADGE: Record<string, string> = {
  WIN: 'green',
  LOSS: 'red',
  BREAKEVEN: '',
  OPEN: 'blue',
};

const BucketTable: React.FC<{ title: string; subtitle: string; items: BucketPerformanceItem[] }> = ({
  title,
  subtitle,
  items,
}) => (
  <div className="card">
    <div className="card-header">
      <div>
        <h2 className="card-title">{title}</h2>
        <div className="card-subtitle">{subtitle}</div>
      </div>
    </div>
    {items.length === 0 ? (
      <div className="empty-state" style={{ padding: 20 }}>No closed trades yet.</div>
    ) : (
      <div className="table-wrap">
        <table className="data-table">
          <thead>
            <tr>
              <th>Bucket</th>
              <th className="num">Trades (W/L)</th>
              <th className="num">Win %</th>
              <th className="num">Avg R</th>
              <th className="num">Net P&L</th>
            </tr>
          </thead>
          <tbody>
            {items.map((b) => (
              <tr key={b.key}>
                <td className="mono" style={{ color: 'var(--text-primary)' }}>{b.key}</td>
                <td className="num mono">{b.trades} ({b.wins}/{b.losses})</td>
                <td className={`num mono ${b.winRatePct >= 50 ? 'pos' : 'warn'}`}>{b.winRatePct.toFixed(1)}%</td>
                <td className={`num mono ${b.avgRMultiple >= 0 ? 'pos' : 'neg'}`}>
                  {b.avgRMultiple >= 0 ? '+' : ''}{b.avgRMultiple.toFixed(2)}R
                </td>
                <td className={`num mono ${b.netPnlInr >= 0 ? 'pos' : 'neg'}`} style={{ fontWeight: 600 }}>
                  {formatInr(b.netPnlInr, true)}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    )}
  </div>
);

export const PerformancePage: React.FC<Props> = ({
  data,
  nowMs,
  strategyFilter,
  modeFilter,
  onStrategyFilterChange,
  onModeFilterChange,
}) => {
  const [outcomeFilter, setOutcomeFilter] = useState<'ALL' | 'WIN' | 'LOSS' | 'OPEN'>('ALL');
  const [search, setSearch] = useState('');

  const overall = data?.overall;
  const strategies = data?.availableStrategies ?? [];

  const filteredTrades = useMemo(() => {
    const list = data?.trades ?? [];
    const q = search.trim().toLowerCase();
    return list.filter((t) => {
      if (outcomeFilter !== 'ALL' && t.outcome !== outcomeFilter) return false;
      if (q && !t.tradingSymbol.toLowerCase().includes(q) && !t.strategyName.toLowerCase().includes(q) && !t.exitReason.toLowerCase().includes(q)) {
        return false;
      }
      return true;
    });
  }, [data?.trades, outcomeFilter, search]);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {data?.dbError && <div className="banner warn">PostgreSQL unavailable: {data.dbError}</div>}

      {/* Filter Bar */}
      <div className="card" style={{ padding: '12px 16px' }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 12 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <Filter size={14} className="info" />
            <label style={{ fontSize: 12, color: 'var(--text-muted)' }}>Strategy</label>
            <select className="input" style={{ width: 220 }} value={strategyFilter} onChange={(e) => onStrategyFilterChange(e.target.value)}>
              <option value="all">All Strategies & Scanners</option>
              {strategies.map((s) => (
                <option key={s} value={s}>{s}</option>
              ))}
            </select>
            <div className="segmented">
              {['all', 'PAPER', 'LIVE'].map((m) => (
                <button key={m} className={`seg-btn ${modeFilter === m ? 'active' : ''}`} onClick={() => onModeFilterChange(m)}>
                  {m === 'all' ? 'All Modes' : m}
                </button>
              ))}
            </div>
          </div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <span style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>
              Cost assumption: <strong className="mono">₹{data?.costPerLotRoundTripInr ?? 100}/lot RT</strong>
            </span>
            <TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} prefix="Updated" />
          </div>
        </div>
      </div>

      {/* KPI Strip */}
      <div className="grid-kpi">
        <div className="card kpi-card">
          <div className="kpi-top"><span className="kpi-label">Net Realized P&L</span><TrendingUp size={14} className={(overall?.totalNetPnlInr ?? 0) >= 0 ? 'pos' : 'neg'} /></div>
          <div className={`kpi-value ${(overall?.totalNetPnlInr ?? 0) >= 0 ? 'pos' : 'neg'}`}>
            {formatInr(overall?.totalNetPnlInr ?? 0, true)}
          </div>
          <div className="kpi-meta">
            <span>Gross: <strong className="mono">{formatInr(overall?.totalGrossPnlInr ?? 0, true)}</strong></span>
            <span>Cost: <strong className="mono">{formatInr(overall?.totalEstimatedCostInr ?? 0)}</strong></span>
          </div>
        </div>

        <div className="card kpi-card">
          <div className="kpi-top"><span className="kpi-label">Win Rate / Closed</span><Award size={14} className="info" /></div>
          <div className="kpi-value">{overall?.closedTrades ? `${overall.winRatePct.toFixed(1)}%` : '—'}</div>
          <div className="kpi-meta">
            <span><strong className="pos">{overall?.wins ?? 0}W</strong> / <strong className="neg">{overall?.losses ?? 0}L</strong></span>
            <span>Open: <strong className="mono">{overall?.openTrades ?? 0}</strong></span>
          </div>
        </div>

        <div className="card kpi-card">
          <div className="kpi-top"><span className="kpi-label">Profit Factor / Payoff</span><Layers size={14} className="info" /></div>
          <div className="kpi-value">{overall?.closedTrades ? overall.profitFactor.toFixed(2) : '—'}</div>
          <div className="kpi-meta">
            <span>Payoff: <strong className="mono">{overall?.closedTrades ? `${overall.payoffRatio.toFixed(2)}x` : '—'}</strong></span>
            <span>Avg Dur: <strong className="mono">{overall?.avgDurationMinutes ?? 0}m</strong></span>
          </div>
        </div>

        <div className="card kpi-card">
          <div className="kpi-top"><span className="kpi-label">Expectancy (₹ / R)</span><TrendingUp size={14} className={(overall?.expectancyInr ?? 0) >= 0 ? 'pos' : 'neg'} /></div>
          <div className={`kpi-value ${(overall?.expectancyInr ?? 0) >= 0 ? 'pos' : 'neg'}`}>
            {overall?.closedTrades ? formatInr(overall.expectancyInr, true) : '—'}
          </div>
          <div className="kpi-meta">
            <span>Avg R: <strong className="mono">{overall?.closedTrades ? `${overall.expectancyR >= 0 ? '+' : ''}${overall.expectancyR.toFixed(2)}R` : '—'}</strong></span>
            <span>MFE/MAE: <strong className="mono">{overall?.avgMfePct ?? 0}%/{overall?.avgMaePct ?? 0}%</strong></span>
          </div>
        </div>

        <div className="card kpi-card">
          <div className="kpi-top"><span className="kpi-label">Max Drawdown</span><TrendingDown size={14} className="neg" /></div>
          <div className="kpi-value neg">{formatInr(overall?.maxDrawdownInr ?? 0)}</div>
          <div className="kpi-meta">
            <span>{formatPct(overall?.maxDrawdownPct ?? 0)} of capital</span>
            <span>Streak: <strong className="pos">{overall?.maxConsecutiveWins ?? 0}W</strong> / <strong className="neg">{overall?.maxConsecutiveLosses ?? 0}L</strong></span>
          </div>
        </div>

        <div className="card kpi-card">
          <div className="kpi-top"><span className="kpi-label">Signals Recorded</span><Filter size={14} className="warn" /></div>
          <div className="kpi-value">{overall?.totalEvaluations ?? 0}</div>
          <div className="kpi-meta">
            <span>Passed: <strong className="pos">{overall?.signalsPassed ?? 0}</strong> ({overall?.signalPassRatePct ?? 0}%)</span>
            <span>Blocked: <strong className="warn">{overall?.signalsBlocked ?? 0}</strong></span>
          </div>
        </div>
      </div>

      {/* All Trade Statistics */}
      <div className="card">
        <div className="card-header">
          <div>
            <h2 className="card-title"><Award size={14} className="info" /> All Trade Statistics ({modeFilter === 'all' ? 'PAPER + LIVE' : modeFilter})</h2>
            <div className="card-subtitle">Complete breakdown of wins, losses, risk, streaks, proposal execution & unrealized MTM</div>
          </div>
          <TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} />
        </div>
        <div className="kv-grid">
          <div className="kv-item"><div className="kv-key">Total / Closed / Open</div><div className="kv-val">{overall?.totalTrades ?? 0} / {overall?.closedTrades ?? 0} / {overall?.openTrades ?? 0}</div></div>
          <div className="kv-item"><div className="kv-key">Wins / Losses / BE</div><div className="kv-val"><span className="pos">{overall?.wins ?? 0}W</span> / <span className="neg">{overall?.losses ?? 0}L</span> / {overall?.breakeven ?? 0}BE</div></div>
          <div className="kv-item"><div className="kv-key">Gross Profit / Loss</div><div className="kv-val"><span className="pos">{formatInr(overall?.grossProfitInr ?? 0)}</span> / <span className="neg">{formatInr(overall?.grossLossInr ?? 0)}</span></div></div>
          <div className="kv-item"><div className="kv-key">Avg Win / Avg Loss</div><div className="kv-val"><span className="pos">{formatInr(overall?.avgWinInr ?? 0)}</span> / <span className="neg">{formatInr(overall?.avgLossInr ?? 0)}</span></div></div>
          <div className="kv-item"><div className="kv-key">Best / Worst Trade</div><div className="kv-val"><span className="pos">{formatInr(overall?.bestTradeInr ?? 0, true)}</span> / <span className="neg">{formatInr(overall?.worstTradeInr ?? 0, true)}</span></div></div>
          <div className="kv-item"><div className="kv-key">Unrealized Net MTM</div><div className={`kv-val ${(overall?.unrealizedNetPnlInr ?? 0) >= 0 ? 'pos' : 'neg'}`}>{formatInr(overall?.unrealizedNetPnlInr ?? 0, true)}</div></div>
          <div className="kv-item"><div className="kv-key">Proposals (Fill / Rej / Exp)</div><div className="kv-val">{overall?.proposalsTotal ?? 0} ({overall?.proposalsFilled ?? 0} / {overall?.proposalsRejected ?? 0} / {overall?.proposalsExpired ?? 0})</div></div>
          <div className="kv-item"><div className="kv-key">Risk-Aborted / Fill Rate</div><div className="kv-val">{overall?.proposalsRiskAborted ?? 0} · {overall?.proposalFillRatePct ?? 0}%</div></div>
        </div>
      </div>

      {/* Strategy-Level Scorecard */}
      <ExpandableCard
        title={<><Award size={14} className="info" /> Strategy-Level Performance Evaluation ({data?.byStrategy.length ?? 0})</>}
        subtitle="Full signal funnel, proposal fill rate, win rate, profit factor, expectancy, R-multiple & drawdown per strategy"
        actions={<TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} />}
      >
        {() =>
          !data?.byStrategy.length ? (
            <div className="empty-state">No strategies or scanner signals recorded in PostgreSQL yet.</div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Strategy / Scanner</th>
                    <th>Type</th>
                    <th className="num">Evals (Pass / Blk)</th>
                    <th className="num">Proposals (Fill)</th>
                    <th className="num">Trades (W/L/O)</th>
                    <th className="num">Win %</th>
                    <th className="num">PF</th>
                    <th className="num">Expectancy</th>
                    <th className="num">Avg R</th>
                    <th className="num">Max DD</th>
                    <th className="num">Gross / Cost</th>
                    <th className="num">Net P&L</th>
                  </tr>
                </thead>
                <tbody>
                  {data.byStrategy.map((s) => (
                    <tr key={s.strategyName}>
                      <td className="mono" style={{ color: 'var(--text-primary)', fontWeight: 600 }}>{s.strategyName}</td>
                      <td><span className={`badge ${s.sourceType === 'STRATEGY' ? 'blue' : ''}`}>{s.sourceType}</span></td>
                      <td className="num mono">
                        {s.totalEvaluations} (<span className="pos">{s.signalsPassed}</span>/<span className="warn">{s.signalsBlocked}</span>)
                      </td>
                      <td className="num mono">{s.proposalsTotal} ({s.proposalsFilled})</td>
                      <td className="num mono">
                        {s.totalTrades} (<span className="pos">{s.wins}</span>/<span className="neg">{s.losses}</span>/{s.openTrades})
                      </td>
                      <td className={`num mono ${s.winRatePct >= 50 ? 'pos' : s.closedTrades ? 'warn' : ''}`}>
                        {s.closedTrades ? `${s.winRatePct.toFixed(1)}%` : '—'}
                      </td>
                      <td className="num mono">{s.closedTrades ? s.profitFactor.toFixed(2) : '—'}</td>
                      <td className={`num mono ${s.expectancyInr >= 0 ? 'pos' : 'neg'}`}>
                        {s.closedTrades ? formatInr(s.expectancyInr, true) : '—'}
                      </td>
                      <td className={`num mono ${s.avgRMultiple >= 0 ? 'pos' : 'neg'}`}>
                        {s.closedTrades ? `${s.avgRMultiple >= 0 ? '+' : ''}${s.avgRMultiple.toFixed(2)}R` : '—'}
                      </td>
                      <td className="num mono neg">{formatInr(s.maxDrawdownInr)}</td>
                      <td className="num mono" style={{ fontSize: 11 }}>
                        {formatInr(s.totalGrossPnlInr, true)} / {formatInr(s.totalEstimatedCostInr)}
                      </td>
                      <td className={`num mono ${s.totalNetPnlInr >= 0 ? 'pos' : 'neg'}`} style={{ fontWeight: 700 }}>
                        {formatInr(s.totalNetPnlInr, true)}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )
        }
      </ExpandableCard>

      {/* Infographics Row: Gate Funnel + Net Equity Curve */}
      <div className="grid-12">
        <div className="card span-5">
          <div className="card-header">
            <div>
              <h2 className="card-title"><Filter size={14} className="warn" /> Signal Gate Funnel Breakdown</h2>
              <div className="card-subtitle">Where candle evaluations passed or got blocked</div>
            </div>
          </div>
          {!overall?.gateBreakdown.length ? (
            <div className="empty-state" style={{ height: 220, justifyContent: 'center' }}>
              No signal gate evaluations recorded yet.
            </div>
          ) : (
            <div style={{ width: '100%', height: 240 }}>
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={overall.gateBreakdown} layout="vertical" margin={{ left: 6, right: 18 }}>
                  <XAxis type="number" stroke="#64748b" fontSize={11} allowDecimals={false} />
                  <YAxis type="category" dataKey="gateStage" stroke="#94a3b8" fontSize={11} width={112} />
                  <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                  <Bar dataKey="count" name="Evaluations" radius={[0, 4, 4, 0]}>
                    {overall.gateBreakdown.map((g) => (
                      <Cell key={g.gateStage} fill={g.gateStage === 'PASSED' ? '#10b981' : g.gateStage === 'SCANNER' ? '#38bdf8' : '#f59e0b'} />
                    ))}
                  </Bar>
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>

        <div className="card span-7">
          <div className="card-header">
            <div>
              <h2 className="card-title">Daily Net P&L & Cumulative Equity Curve</h2>
              <div className="card-subtitle">After round-trip brokerage/cost assumptions</div>
            </div>
            <TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} />
          </div>
          {!overall?.equityCurve.length ? (
            <div className="empty-state" style={{ height: 220, justifyContent: 'center' }}>
              No closed trades yet to plot the net equity curve.
            </div>
          ) : (
            <div style={{ width: '100%', height: 240 }}>
              <ResponsiveContainer width="100%" height="100%">
                <ComposedChart data={overall.equityCurve}>
                  <CartesianGrid stroke="rgba(148,163,184,0.08)" strokeDasharray="3 3" />
                  <XAxis dataKey="dateIst" stroke="#64748b" fontSize={11} />
                  <YAxis stroke="#64748b" fontSize={11} />
                  <ReferenceLine y={0} stroke="#475569" />
                  <Tooltip
                    contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }}
                    formatter={(val) => formatInr(Number(val ?? 0), true)}
                  />
                  <Bar dataKey="netPnlInr" name="Daily Net P&L" radius={[4, 4, 0, 0]}>
                    {overall.equityCurve.map((d) => (
                      <Cell key={d.dateIst} fill={d.netPnlInr >= 0 ? '#10b981' : '#ef4444'} />
                    ))}
                  </Bar>
                  <Line type="monotone" dataKey="cumulativeNetPnlInr" name="Cumulative Net" stroke="#38bdf8" strokeWidth={2} dot={{ r: 3 }} />
                </ComposedChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>
      </div>

      {/* Dimensional Breakdowns */}
      <div className="grid-12">
        <div className="span-4"><BucketTable title="By Direction" subtitle="Call (CE) vs Put (PE)" items={overall?.byDirection ?? []} /></div>
        <div className="span-4"><BucketTable title="By Entry Window" subtitle="Morning (<12:00) vs Afternoon" items={overall?.byEntryWindow ?? []} /></div>
        <div className="span-4"><BucketTable title="By Exit Reason" subtitle="Hard SL, T1, 9 EMA, Time-Stop, EOD" items={overall?.byExitReason ?? []} /></div>
      </div>

      {/* Trade-Level Evaluation Table */}
      <ExpandableCard
        title={`Trade-Level Performance Evaluation (${filteredTrades.length})`}
        subtitle="R-multiple, net P&L, MFE/MAE excursions, duration & linked signal metrics (RVOL, VIX, Squeeze, AI score)"
        actions={
          <>
            <input
              className="input"
              style={{ width: 170 }}
              placeholder="Search symbol / exit…"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
            <div className="segmented">
              {(['ALL', 'WIN', 'LOSS', 'OPEN'] as const).map((o) => (
                <button key={o} className={`seg-btn ${outcomeFilter === o ? 'active' : ''}`} onClick={() => setOutcomeFilter(o)}>
                  {o}
                </button>
              ))}
            </div>
          </>
        }
      >
        {(isFullscreen) =>
          filteredTrades.length === 0 ? (
            <div className="empty-state">No trades match the current filters.</div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Symbol / Strategy</th>
                    <th>Mode / Dir</th>
                    <th>Outcome</th>
                    <th className="num">Entry → Exit</th>
                    <th className="num">Gross / Cost</th>
                    <th className="num">Net P&L</th>
                    <th className="num">Ret %</th>
                    <th className="num">R-Mult</th>
                    <th className="num">MFE / MAE</th>
                    <th>Exit / Dur</th>
                    {isFullscreen && <th className="num">RVOL / VIX / Sqz / AI</th>}
                    {isFullscreen && <th>Window / Regime</th>}
                    <th>Opened (IST)</th>
                  </tr>
                </thead>
                <tbody>
                  {filteredTrades.map((t) => (
                    <tr key={t.positionId}>
                      <td>
                        <div className="mono" style={{ color: 'var(--text-primary)', fontWeight: 600 }}>{t.tradingSymbol}</div>
                        <div className="muted" style={{ fontSize: 10.5 }}>{t.strategyName}</div>
                      </td>
                      <td>
                        <span className={`badge ${t.executionMode === 'LIVE' ? 'red' : 'blue'}`} style={{ marginRight: 4 }}>{t.executionMode}</span>
                        <span className={`badge ${t.direction === 'LongCE' ? 'green' : 'red'}`}>{t.direction === 'LongCE' ? 'CE' : 'PE'}</span>
                      </td>
                      <td><span className={`badge ${OUTCOME_BADGE[t.outcome] ?? ''}`}>{t.outcome}</span></td>
                      <td className="num mono">
                        <div>₹{t.entryPrice.toFixed(1)} → ₹{(t.exitPrice ?? t.currentLtp).toFixed(1)}</div>
                        <div style={{ fontSize: 10 }}>
                          <span className="neg">SL ₹{t.hardSlPrice.toFixed(1)}</span> · <span className="pos">T ₹{t.target1Price.toFixed(1)}</span>
                        </div>
                      </td>
                      <td className="num mono" style={{ fontSize: 11 }}>
                        {formatInr(t.grossPnlInr, true)} / {formatInr(t.estimatedCostInr)}
                      </td>
                      <td className={`num mono ${t.netPnlInr >= 0 ? 'pos' : 'neg'}`} style={{ fontWeight: 700 }}>
                        {formatInr(t.netPnlInr, true)}
                      </td>
                      <td className={`num mono ${t.returnPct >= 0 ? 'pos' : 'neg'}`}>{formatPct(t.returnPct, true)}</td>
                      <td className={`num mono ${t.rMultiple >= 0 ? 'pos' : 'neg'}`} style={{ fontWeight: 600 }}>
                        {t.rMultiple >= 0 ? '+' : ''}{t.rMultiple.toFixed(2)}R
                      </td>
                      <td className="num mono" style={{ fontSize: 11 }}>
                        <span className="pos">+{t.mfePct.toFixed(1)}%</span> / <span className="neg">{t.maePct.toFixed(1)}%</span>
                      </td>
                      <td style={{ fontSize: 11 }}>
                        <span className="badge">{t.exitReason}</span>
                        {t.durationMinutes !== null && <div className="mono muted">{t.durationMinutes.toFixed(1)}m</div>}
                      </td>
                      {isFullscreen && (
                        <td className="num mono" style={{ fontSize: 11 }}>
                          {t.signalRvol !== null ? `${t.signalRvol.toFixed(2)}x` : '—'} / {t.signalVix !== null ? t.signalVix.toFixed(1) : '—'} / {t.squeezeBarsCount ?? '—'}b / {t.aiConfidenceScore !== null ? `${t.aiConfidenceScore}/10` : '—'}
                        </td>
                      )}
                      {isFullscreen && (
                        <td style={{ fontSize: 11 }}>
                          {t.entryWindow}
                          {t.regime && <div className="muted">{t.regime}</div>}
                        </td>
                      )}
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(t.openedAtUtc)}</td>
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
