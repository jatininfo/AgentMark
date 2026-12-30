import React, { useState } from 'react';
import { Check, ClipboardCheck, ShieldX, Sparkles, Timer } from 'lucide-react';
import { Bar, BarChart, Cell, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import type { OverviewResponse, ProposalItem, ProposalsResponse } from '../types';
import { formatInr, formatIstDateTime, formatPct, formatPrice } from '../lib/format';
import { PriceRangeLadder, RadialGauge, TimestampBadge } from '../components/Infographics';
import { ExpandableCard } from '../components/ExpandableCard';
import { UnderlyingScoreBars } from '../components/UnderlyingScoreBars';
import { useUnderlyingScores } from '../hooks/useUnderlyingScores';

interface Props {
  data?: ProposalsResponse;
  overview?: OverviewResponse;
  nowMs: number;
  busyProposalId: string | null;
  onDecision: (proposalId: string, action: 'approve' | 'half' | 'reject') => void;
  onNavigate?: (tab: string) => void;
  onSync?: () => void;
}

const STATUS_BADGE: Record<string, string> = {
  Filled: 'green',
  Approved: 'green',
  Notified: 'amber',
  Executing: 'blue',
  Rejected: 'red',
  AbortedByRiskGate: 'red',
  Failed: 'red',
  Expired: '',
};

const BAR_COLORS: Record<string, string> = {
  Filled: '#10b981',
  Approved: '#14b8a6',
  Notified: '#f59e0b',
  Executing: '#38bdf8',
  Rejected: '#ef4444',
  AbortedByRiskGate: '#f97316',
  Failed: '#dc2626',
  Expired: '#64748b',
};

export const ProposalsPage: React.FC<Props> = ({ data, overview, nowMs, busyProposalId, onDecision, onNavigate, onSync }) => {
  const [filter, setFilter] = useState('all');

  const items = data?.items ?? [];
  const pending = items.filter((p) => p.isActionable && new Date(p.expiresAtUtc).getTime() > nowMs);
  const filtered = filter === 'all' ? items : items.filter((p) => p.status.toLowerCase() === filter.toLowerCase());
  const { getScore } = useUnderlyingScores(items.map((p) => p.underlying || p.contract.tradingSymbol));

  const chartData = Object.entries(data?.statusBreakdown ?? {}).map(([status, count]) => ({
    status,
    count,
  }));

  const renderPendingCard = (p: ProposalItem) => {
    const remainingSec = Math.max(0, Math.ceil((new Date(p.expiresAtUtc).getTime() - nowMs) / 1000));
    const totalSec = Math.max(1, p.totalTtlSeconds);
    const isBusy = busyProposalId === p.proposalId;
    const isCe = p.direction === 'LongCE';

    return (
      <div
        key={p.proposalId}
        className="card"
        style={{
          borderColor: remainingSec <= 30 ? 'var(--red-border)' : 'var(--amber-border)',
          display: 'flex',
          flexDirection: 'column',
          gap: 14,
        }}
      >
        <div style={{ display: 'flex', alignItems: 'flex-start', justifyContent: 'space-between', gap: 12, flexWrap: 'wrap' }}>
          <div>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
              <span className={`badge ${isCe ? 'green' : 'red'}`}>{isCe ? 'CALL (CE)' : 'PUT (PE)'}</span>
              <span className="badge blue">{p.contract.regime}</span>
              {p.contract.useNextWeeklyExpiry && <span className="badge amber">NEXT WEEKLY</span>}
            </div>
            <h3 className="mono" style={{ margin: '8px 0 2px', fontSize: 18 }}>{p.contract.tradingSymbol}</h3>
            <div style={{ fontSize: 12, color: 'var(--text-muted)' }}>
              {p.lots} lots ({p.quantity} qty) · Expiry {p.contract.expiryDate} ({p.contract.tradingDaysToExpiry} DTE) · Max Risk <strong className="neg mono">{formatInr(p.maxRiskInr)}</strong>
            </div>
            <div style={{ marginTop: 8 }}>
              <UnderlyingScoreBars score={getScore(p.underlying || p.contract.tradingSymbol)} />
            </div>
          </div>

          <div style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
            {(() => {
              const aiScore = p.aiConfidenceScore > 10
                ? Math.min(10, Math.max(1, Math.round(p.aiConfidenceScore / 10)))
                : Math.min(10, Math.max(1, p.aiConfidenceScore));
              return (
                <RadialGauge
                  value={aiScore}
                  max={10}
                  size={76}
                  strokeWidth={7}
                  color={aiScore >= 7 ? 'var(--green)' : aiScore >= 5 ? 'var(--amber)' : 'var(--red)'}
                  centerLabel={`${aiScore}/10`}
                  subLabel="AI"
                />
              );
            })()}
            <RadialGauge
              value={remainingSec}
              max={totalSec}
              size={76}
              strokeWidth={7}
              color={remainingSec <= 30 ? 'var(--red)' : 'var(--amber)'}
              centerLabel={`${remainingSec}s`}
              subLabel="TTL"
            />
          </div>
        </div>

        <PriceRangeLadder sl={p.hardSlPrice} entry={p.entryPrice} target={p.target1Price} />

        <div className="kv-grid">
          <div className="kv-item">
            <div className="kv-key">Greeks (Δ / Γ / Θ / ν)</div>
            <div className="kv-val">
              {p.contract.delta.toFixed(2)} / {p.contract.gamma.toFixed(3)} / {p.contract.theta.toFixed(1)} / {p.contract.vega.toFixed(2)}
            </div>
          </div>
          <div className="kv-item">
            <div className="kv-key">IV / Spread / OI</div>
            <div className="kv-val">
              {p.contract.impliedVolatility.toFixed(1)}% · {formatPct(p.contract.bidAskSpreadPct * 100)} · {p.contract.openInterest.toLocaleString('en-IN')}
            </div>
          </div>
          <div className="kv-item">
            <div className="kv-key">Futures SL / Time-Stop</div>
            <div className="kv-val">₹{formatPrice(p.structuralSlFutures)} · {p.contract.timeStopMinutes}m</div>
          </div>
          <div className="kv-item">
            <div className="kv-key">Efficiency / Target RR</div>
            <div className="kv-val">{p.contract.efficiencyScore.toFixed(2)} · 1:{p.contract.targetOneRrRatio.toFixed(1)}</div>
          </div>
        </div>

        {p.aiRationale.length > 0 && (
          <div className="kv-item">
            <div className="kv-key" style={{ display: 'flex', alignItems: 'center', gap: 5 }}>
              <Sparkles size={11} className="info" /> AI Enrichment Rationale
            </div>
            <ul style={{ margin: '6px 0 0', paddingLeft: 18, color: 'var(--text-secondary)', fontSize: 12.5 }}>
              {p.aiRationale.map((r, i) => <li key={i} style={{ marginBottom: 3 }}>{r}</li>)}
            </ul>
          </div>
        )}

        <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 10 }}>
          <div style={{ display: 'flex', gap: 12, flexWrap: 'wrap' }}>
            <TimestampBadge utc={p.createdAtUtc} nowMs={nowMs} prefix="Created" />
            <TimestampBadge utc={p.expiresAtUtc} nowMs={nowMs} prefix="Expires" />
          </div>
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
            <button
              className="btn btn-primary"
              disabled={isBusy || remainingSec === 0}
              onClick={() => onDecision(p.proposalId, 'approve')}
            >
              <Check size={14} /> Approve Full ({p.lots}L)
            </button>
            <button
              className="btn btn-amber"
              disabled={isBusy || remainingSec === 0}
              onClick={() => onDecision(p.proposalId, 'half')}
            >
              <Timer size={14} /> Approve Half ({Math.max(1, Math.floor(p.lots / 2))}L)
            </button>
            <button
              className="btn btn-danger"
              disabled={isBusy || remainingSec === 0}
              onClick={() => onDecision(p.proposalId, 'reject')}
            >
              <ShieldX size={14} /> Reject
            </button>
          </div>
        </div>
      </div>
    );
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {data?.dbError && <div className="banner warn">PostgreSQL unavailable: {data.dbError}</div>}

      {/* Pending Queue */}
      <div className="card">
        <div className="card-header">
          <div>
            <h2 className="card-title"><ClipboardCheck size={14} className="warn" /> Pending HITL Proposals ({pending.length})</h2>
            <div className="card-subtitle">Synced with Telegram via Redis proposal lock — deciding here or in Telegram prevents double execution</div>
          </div>
          <TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} prefix="Synced" />
        </div>
        {pending.length === 0 ? (
          <div className="empty-state" style={{ gap: 10 }}>
            <ClipboardCheck size={24} className="muted" />
            <span style={{ fontWeight: 600, color: 'var(--text-primary)' }}>No active proposals awaiting approval right now.</span>
            <span style={{ fontSize: 12, maxWidth: 680 }}>
              Proposals appear here (and in Telegram) whenever <strong>V-Squeeze</strong> triggers inside an active window or a <strong>Scanner</strong> finds a confirmed setup requiring approval.
            </span>
            {overview && (
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, justifyContent: 'center', marginTop: 4 }}>
                <span className={`badge ${overview.executionMode === 'LIVE' ? 'red' : 'blue'}`}>Mode: {overview.executionMode}</span>
                <span className={`badge ${overview.sessionState.includes('Active') ? 'green' : 'amber'}`}>{overview.sessionState}</span>
                <span className={`badge ${overview.feeds.marketFeedConnected ? 'green' : 'amber'}`}>
                  Market Feed: {overview.feeds.marketFeedConnected ? 'UP' : 'DOWN'}
                </span>
                {overview.pipelineDiagnostics && (
                  <>
                    <span className={`badge ${overview.pipelineDiagnostics.warmupBars >= overview.pipelineDiagnostics.minWarmupBars ? 'green' : 'amber'}`}>
                      5m Bars: {overview.pipelineDiagnostics.warmupBars}/{overview.pipelineDiagnostics.minWarmupBars}
                    </span>
                    <span className={`badge ${overview.pipelineDiagnostics.optionChainSnapshots >= 2 ? 'green' : 'amber'}`}>
                      OI Snapshots: {overview.pipelineDiagnostics.optionChainSnapshots}/2
                    </span>
                    <span className="badge blue">
                      Signals Logged: {overview.pipelineDiagnostics.totalSignalEvaluations} ({overview.pipelineDiagnostics.passedSignalsCount} passed)
                    </span>
                  </>
                )}
              </div>
            )}
            {overview?.pipelineDiagnostics && Object.keys(overview.pipelineDiagnostics.signalGateCounts).length > 0 && (
              <div style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>
                Top blocked gates:{' '}
                <span className="mono">
                  {Object.entries(overview.pipelineDiagnostics.signalGateCounts)
                    .sort((a, b) => b[1] - a[1])
                    .slice(0, 5)
                    .map(([g, c]) => `${g}:${c}`)
                    .join(' · ')}
                </span>
              </div>
            )}
            <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 4 }}>
              {onSync && <button className="btn btn-sm" onClick={onSync}>Sync Market Data</button>}
              {onNavigate && <button className="btn btn-sm" onClick={() => onNavigate('orders')}>Inspect Signal Gate Logs</button>}
              {onNavigate && <button className="btn btn-sm" onClick={() => onNavigate('ume-scanners')}>Run Scanners (12)</button>}
              {onNavigate && <button className="btn btn-sm" onClick={() => onNavigate('health')}>Execution Settings</button>}
            </div>
          </div>
        ) : (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
            {pending.map(renderPendingCard)}
          </div>
        )}
      </div>

      {/* Breakdown Chart */}
      {chartData.length > 0 && (
        <div className="card">
          <div className="card-header">
            <div>
              <h2 className="card-title">Proposal Outcome Distribution</h2>
              <div className="card-subtitle">Counts across the most recent 50 proposals</div>
            </div>
            <TimestampBadge utc={data?.generatedAtUtc} nowMs={nowMs} />
          </div>
          <div style={{ width: '100%', height: 210 }}>
            <ResponsiveContainer width="100%" height="100%">
              <BarChart data={chartData}>
                <XAxis dataKey="status" stroke="#64748b" fontSize={11} />
                <YAxis stroke="#64748b" fontSize={11} allowDecimals={false} />
                <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                <Bar dataKey="count" radius={[6, 6, 0, 0]}>
                  {chartData.map((entry) => (
                    <Cell key={entry.status} fill={BAR_COLORS[entry.status] ?? '#64748b'} />
                  ))}
                </Bar>
              </BarChart>
            </ResponsiveContainer>
          </div>
        </div>
      )}

      {/* History Table */}
      <ExpandableCard
        title={`Proposal History (${filtered.length})`}
        subtitle="Full audit trail with creation, expiry, and decision timestamps (IST)"
        actions={
          <div className="segmented">
            {['all', 'Notified', 'Filled', 'Rejected', 'Expired', 'AbortedByRiskGate'].map((s) => (
              <button key={s} className={`seg-btn ${filter === s ? 'active' : ''}`} onClick={() => setFilter(s)}>
                {s === 'AbortedByRiskGate' ? 'Risk Abort' : s === 'all' ? 'All' : s}
              </button>
            ))}
          </div>
        }
      >
        {() =>
          filtered.length === 0 ? (
            <div className="empty-state">No proposals match the selected filter.</div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Contract</th>
                    <th>Dir</th>
                    <th className="num">Qty / Lots</th>
                    <th className="num">Entry / SL / T1</th>
                    <th className="num">Max Risk</th>
                    <th className="center">AI</th>
                    <th>Status</th>
                    <th>Created (IST)</th>
                    <th>Decided (IST)</th>
                    <th>Notes</th>
                  </tr>
                </thead>
                <tbody>
                  {filtered.map((p) => (
                    <tr key={p.proposalId}>
                      <td className="mono" style={{ color: 'var(--text-primary)' }}>
                        <div>{p.contract.tradingSymbol}</div>
                        <div style={{ marginTop: 3 }}>
                          <UnderlyingScoreBars score={getScore(p.underlying || p.contract.tradingSymbol)} compact />
                        </div>
                      </td>
                      <td>
                        <span className={`badge ${p.direction === 'LongCE' ? 'green' : 'red'}`}>
                          {p.direction === 'LongCE' ? 'CE' : 'PE'}
                        </span>
                      </td>
                      <td className="num mono">{p.quantity} ({p.lots}L)</td>
                      <td className="num mono">
                        ₹{p.entryPrice.toFixed(1)} / <span className="neg">{p.hardSlPrice.toFixed(1)}</span> / <span className="pos">{p.target1Price.toFixed(1)}</span>
                      </td>
                      <td className="num mono">{formatInr(p.maxRiskInr)}</td>
                      <td className="center mono">
                        {(p.aiConfidenceScore > 10 ? Math.min(10, Math.max(1, Math.round(p.aiConfidenceScore / 10))) : Math.min(10, Math.max(1, p.aiConfidenceScore)))}/10
                      </td>
                      <td><span className={`badge ${STATUS_BADGE[p.status] ?? ''}`}>{p.status}</span></td>
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(p.createdAtUtc)}</td>
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(p.decidedAtUtc)}</td>
                      <td style={{ maxWidth: 220 }}>{p.decisionNotes ?? '—'}</td>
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
