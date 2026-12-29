import React from 'react';
import {
  Activity,
  ArrowRight,
  Brain,
  CheckCircle2,
  ClipboardCheck,
  Database,
  Play,
  RefreshCw,
  ShieldAlert,
  ShieldCheck,
  Square,
  TrendingUp,
  Wallet,
  XCircle,
  Zap,
} from 'lucide-react';
import { Cell, Pie, PieChart, ResponsiveContainer, Tooltip } from 'recharts';
import type { FundsResponse, HealthResponse, OverviewResponse, ProposalItem } from '../types';
import {
  formatCompactNumber,
  formatInr,
  formatPct,
  formatPrice,
  getIstMinutesOfDay,
} from '../lib/format';
import {
  MarketSessionTimeline,
  RadialGauge,
  TimestampBadge,
  VixRegimeMeter,
} from '../components/Infographics';

const STATUS_COLORS: Record<string, string> = {
  Filled: '#10b981',
  Notified: '#38bdf8',
  Approved: '#14b8a6',
  Executing: '#0ea5e9',
  Rejected: '#ef4444',
  Expired: '#64748b',
  AbortedByRiskGate: '#f59e0b',
  Failed: '#dc2626',
  Created: '#94a3b8',
};

interface Props {
  overview: OverviewResponse;
  health?: HealthResponse;
  funds?: FundsResponse;
  pendingProposals?: ProposalItem[];
  busyProposalId?: string | null;
  nowMs: number;
  busyAction: string | null;
  onSync: () => void;
  onRefreshHealth: () => void;
  onSquareOff: () => void;
  onKill: () => void;
  onResume: () => void;
  onDecision?: (proposalId: string, action: 'approve' | 'half' | 'reject') => void;
  onNavigate: (tab: string) => void;
}

export const OverviewPage: React.FC<Props> = ({
  overview,
  health,
  funds,
  pendingProposals = [],
  busyProposalId = null,
  nowMs,
  busyAction,
  onSync,
  onRefreshHealth,
  onSquareOff,
  onKill,
  onResume,
  onDecision,
  onNavigate,
}) => {
  const { pnl, risk, vix, feeds, instruments, activity, services } = overview;

  const proposalDonut = Object.entries(activity.recentProposalStatus ?? {})
    .map(([name, value]) => ({ name, value }))
    .filter((x) => x.value > 0);

  const depMap = new Map(health?.dependencies.map((d) => [d.name, d]) ?? []);
  const pgStatus = depMap.get('postgres')?.status ?? 'skipped';
  const redisStatus = depMap.get('redis')?.status ?? 'skipped';
  const dhanRestStatus = depMap.get('dhanRest')?.status ?? 'skipped';

  const pipelineNodes = [
    {
      label: 'DhanHQ Feed',
      status: feeds.marketFeedConnected ? 'healthy' : dhanRestStatus === 'skipped' ? 'skipped' : 'degraded',
      detail: feeds.marketFeedConnected
        ? `Fut ₹${formatPrice(instruments.futuresLtp)}`
        : feeds.lastMarketDisconnectCode
          ? `DC code ${feeds.lastMarketDisconnectCode}`
          : 'Idle / Offline',
      ts: feeds.lastMarketTickAtUtc,
    },
    {
      label: 'V-Squeeze Strategy',
      status: overview.pipelineDiagnostics
        ? (overview.pipelineDiagnostics.warmupBars >= overview.pipelineDiagnostics.minWarmupBars && overview.pipelineDiagnostics.optionChainSnapshots >= 2 ? 'healthy' : 'degraded')
        : (instruments.scripMasterCount > 0 ? 'healthy' : 'skipped'),
      detail: overview.pipelineDiagnostics
        ? `Bars ${overview.pipelineDiagnostics.warmupBars}/${overview.pipelineDiagnostics.minWarmupBars} · OI ${overview.pipelineDiagnostics.optionChainSnapshots}/2`
        : (instruments.activeFutureSymbol ?? 'Waiting scrip sync'),
      ts: activity.latestSignalAtUtc ?? instruments.scripMasterLastSyncedAtUtc,
    },
    {
      label: 'AI Enrichment',
      status: services.aiEnabled ? 'healthy' : 'skipped',
      detail: services.aiEnabled ? services.aiModel : 'Deterministic fallback',
      ts: activity.latestProposalAtUtc,
    },
    {
      label: 'Pre-Trade Risk',
      status: overview.isSystemHalted ? 'unhealthy' : pnl.drawdownUsedPct >= 80 ? 'degraded' : 'healthy',
      detail: overview.isSystemHalted
        ? 'HALTED'
        : `DD ${pnl.drawdownUsedPct.toFixed(0)}% · Loss ${risk.consecutiveLosses}/${risk.maxConsecutiveLosses}`,
      ts: overview.generatedAtUtc,
    },
    {
      label: 'HITL Approval',
      status: activity.pendingProposalsCount > 0 ? 'degraded' : services.telegramConfigured ? 'healthy' : 'skipped',
      detail: activity.pendingProposalsCount > 0
        ? `${activity.pendingProposalsCount} pending decision`
        : services.telegramConfigured
          ? 'Telegram + Web ready'
          : 'Web console ready',
      ts: activity.latestProposalAtUtc,
    },
    {
      label: 'Execution & Store',
      status: pgStatus === 'unhealthy' || redisStatus === 'unhealthy' ? 'unhealthy' : feeds.orderFeedConnected || overview.executionMode === 'PAPER' ? 'healthy' : 'degraded',
      detail: `${overview.executionMode} · ${risk.openPositions}/${risk.maxOpenPositions} pos`,
      ts: health?.checkedAtUtc ?? overview.generatedAtUtc,
    },
  ];

  const statusDotClass = (s: string) =>
    s === 'healthy' ? 'live' : s === 'unhealthy' ? 'err' : s === 'degraded' ? 'warn' : '';

  const drawdownColor =
    pnl.drawdownUsedPct >= 80 ? 'var(--red)' : pnl.drawdownUsedPct >= 50 ? 'var(--amber)' : 'var(--green)';

  const istMin = getIstMinutesOfDay(overview.serverTimeUtc);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {/* Halt or Pending Proposal Banners */}
      {overview.isSystemHalted && (
        <div className="banner danger">
          <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
            <ShieldAlert size={18} />
            <div>
              <strong>SYSTEM HALTED</strong> — {overview.haltReason || 'Emergency kill switch is active.'}
            </div>
          </div>
          <button
            className="btn btn-primary btn-sm"
            disabled={busyAction !== null}
            onClick={onResume}
          >
            <Play size={13} /> Resume Trading
          </button>
        </div>
      )}

      {!overview.isSystemHalted && pendingProposals.length > 0 && (
        <div className="card" style={{ borderColor: 'var(--amber-border)' }}>
          <div className="card-header">
            <div>
              <h2 className="card-title"><ClipboardCheck size={14} className="warn" /> Pending Approvals ({pendingProposals.length}) — Synced with Telegram</h2>
              <div className="card-subtitle">
                {overview.executionMode === 'LIVE'
                  ? 'LIVE MODE: Approving sends the order to DhanHQ after PreTradeRiskGate check.'
                  : 'PAPER MODE: Approving executes locally only (never sent to broker) and tracks full P&L.'}
              </div>
            </div>
            <button className="btn btn-sm" onClick={() => onNavigate('proposals')}>
              Open Full Queue <ArrowRight size={12} />
            </button>
          </div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
            {pendingProposals.slice(0, 5).map((p) => {
              const remSec = Math.max(0, Math.ceil((new Date(p.expiresAtUtc).getTime() - nowMs) / 1000));
              const isBusy = busyProposalId === p.proposalId;
              return (
                <div
                  key={p.proposalId}
                  style={{
                    display: 'flex',
                    alignItems: 'center',
                    justifyContent: 'space-between',
                    flexWrap: 'wrap',
                    gap: 10,
                    padding: '10px 12px',
                    borderRadius: 10,
                    background: 'var(--bg-subtle)',
                    border: '1px solid var(--border-default)',
                  }}
                >
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 3 }}>
                    <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
                      <span className={`badge ${p.direction === 'LongCE' ? 'green' : 'red'}`}>{p.direction === 'LongCE' ? 'CE / LONG' : 'PE / SHORT'}</span>
                      <strong className="mono">{p.contract.tradingSymbol}</strong>
                      <span className="badge blue">{p.lots}L ({p.quantity} qty)</span>
                      <span className={`badge ${remSec <= 30 ? 'red' : 'amber'}`}>{remSec}s left</span>
                    </div>
                    <div className="mono" style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>
                      Execute ₹{p.entryPrice.toFixed(2)} · SL <span className="neg">₹{p.hardSlPrice.toFixed(2)}</span> · T1 <span className="pos">₹{p.target1Price.toFixed(2)}</span> · Max Risk {formatInr(p.maxRiskInr)} · AI {p.aiConfidenceScore}/10
                    </div>
                  </div>
                  {onDecision && (
                    <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
                      <button className="btn btn-primary btn-sm" disabled={isBusy || remSec === 0} onClick={() => onDecision(p.proposalId, 'approve')}>
                        Approve ({p.lots}L)
                      </button>
                      <button className="btn btn-amber btn-sm" disabled={isBusy || remSec === 0} onClick={() => onDecision(p.proposalId, 'half')}>
                        Half ({Math.max(1, Math.floor(p.lots / 2))}L)
                      </button>
                      <button className="btn btn-danger btn-sm" disabled={isBusy || remSec === 0} onClick={() => onDecision(p.proposalId, 'reject')}>
                        Reject
                      </button>
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        </div>
      )}

      {!overview.isSystemHalted && pendingProposals.length === 0 && activity.pendingProposalsCount > 0 && (
        <div className="banner warn">
          <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
            <ClipboardCheck size={18} />
            <span>
              <strong>{activity.pendingProposalsCount} trade proposal(s)</strong> awaiting HITL approval before TTL expiry.
            </span>
          </div>
          <button className="btn btn-amber btn-sm" onClick={() => onNavigate('proposals')}>
            Review Now <ArrowRight size={13} />
          </button>
        </div>
      )}

      {/* Quick Action Bar */}
      <div className="card" style={{ padding: '12px 16px' }}>
        <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 10 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <span className={`badge ${overview.executionMode === 'LIVE' ? 'red' : 'blue'}`}>
              {overview.executionMode} MODE
            </span>
            <span className={`badge ${overview.isSystemHalted ? 'red' : 'green'}`}>
              {overview.isSystemHalted ? 'HALTED' : 'ACTIVE'}
            </span>
            {overview.cooldownActive && <span className="badge amber">COOLDOWN ACTIVE</span>}
            <TimestampBadge utc={overview.generatedAtUtc} nowMs={nowMs} prefix="Overview" staleAfterSec={15} />
          </div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
            <button className="btn btn-sm" disabled={busyAction !== null} onClick={onSync}>
              <RefreshCw size={13} /> {busyAction === 'sync' ? 'Syncing…' : 'Sync Market Data'}
            </button>
            <button className="btn btn-sm" disabled={busyAction !== null} onClick={onRefreshHealth}>
              <Activity size={13} /> {busyAction === 'health' ? 'Checking…' : 'Re-check Health'}
            </button>
            <button
              className="btn btn-amber btn-sm"
              disabled={busyAction !== null || risk.openPositions === 0}
              onClick={onSquareOff}
            >
              <Square size={12} /> Square Off ({risk.openPositions})
            </button>
            {overview.isSystemHalted ? (
              <button className="btn btn-primary btn-sm" disabled={busyAction !== null} onClick={onResume}>
                <Play size={12} /> Resume
              </button>
            ) : (
              <button className="btn btn-danger btn-sm" disabled={busyAction !== null} onClick={onKill}>
                <ShieldAlert size={13} /> Kill Switch
              </button>
            )}
          </div>
        </div>
      </div>

      {/* Live Engine Pipeline Infographic */}
      <div className="card">
        <div className="card-header">
          <div>
            <h2 className="card-title"><Zap size={14} className="info" /> Live Execution Pipeline</h2>
            <div className="card-subtitle">End-to-end health & latest activity timestamp across every trading stage</div>
          </div>
          <TimestampBadge utc={health?.checkedAtUtc ?? overview.generatedAtUtc} nowMs={nowMs} prefix="Health" />
        </div>
        <div className="pipeline">
          {pipelineNodes.map((node, idx) => (
            <React.Fragment key={node.label}>
              <div className="pipe-node">
                <div className="pipe-node-top">
                  <span className="pipe-label">{node.label}</span>
                  <span className={`pulse-dot ${statusDotClass(node.status)}`} title={node.status} />
                </div>
                <div className="pipe-detail mono">{node.detail}</div>
                <div style={{ marginTop: 2 }}>
                  <TimestampBadge utc={node.ts} nowMs={nowMs} prefix="" />
                </div>
              </div>
              {idx < pipelineNodes.length - 1 && (
                <div className="pipe-arrow"><ArrowRight size={14} /></div>
              )}
            </React.Fragment>
          ))}
        </div>
      </div>

      {/* Primary KPI Grid */}
      <div className="grid-kpi">
        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">Total Day P&L</span>
            <TrendingUp size={15} className={pnl.totalInr >= 0 ? 'pos' : 'neg'} />
          </div>
          <div className={`kpi-value ${pnl.totalInr > 0 ? 'pos' : pnl.totalInr < 0 ? 'neg' : ''}`}>
            {formatInr(pnl.totalInr, true)}
          </div>
          <div className="kpi-meta">
            <span>Realized: <span className="mono">{formatInr(pnl.realizedInr, true)}</span></span>
            <span className="mono">{formatPct(pnl.returnOnCapitalPct, true)}</span>
          </div>
          <TimestampBadge utc={overview.generatedAtUtc} nowMs={nowMs} />
        </div>

        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">Unrealized MTM</span>
            <Activity size={15} className={pnl.unrealizedInr >= 0 ? 'pos' : 'neg'} />
          </div>
          <div className={`kpi-value ${pnl.unrealizedInr > 0 ? 'pos' : pnl.unrealizedInr < 0 ? 'neg' : ''}`}>
            {formatInr(pnl.unrealizedInr, true)}
          </div>
          <div className="kpi-meta">
            <span>Open positions: <strong className="mono">{risk.openPositions}/{risk.maxOpenPositions}</strong></span>
            <span>Risk/trade: <span className="mono">{formatInr(pnl.maxRiskPerTradeInr)}</span></span>
          </div>
          <TimestampBadge utc={feeds.lastMarketTickAtUtc ?? overview.generatedAtUtc} nowMs={nowMs} prefix="Tick" />
        </div>

        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">{instruments.primaryUnderlying} Futures</span>
            <Database size={15} className="info" />
          </div>
          <div className="kpi-value">
            {instruments.futuresLtp ? `₹${formatPrice(instruments.futuresLtp)}` : '—'}
          </div>
          <div className="kpi-meta">
            <span>{instruments.activeFutureSymbol ?? 'No contract'}</span>
            <span>Spot: <span className="mono">{instruments.spotLtp ? formatPrice(instruments.spotLtp) : '—'}</span></span>
          </div>
          <TimestampBadge utc={instruments.scripMasterLastSyncedAtUtc} nowMs={nowMs} prefix="Scrip" />
        </div>

        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">Capital / Margin</span>
            <Wallet size={15} className="pos" />
          </div>
          <div className="kpi-value">
            {funds?.available && funds.availableBalance !== undefined
              ? formatInr(funds.availableBalance)
              : formatInr(pnl.capitalInr)}
          </div>
          <div className="kpi-meta">
            <span>{funds?.available ? 'DhanHQ Available' : 'Configured Capital'}</span>
            <span>{funds?.available ? `Used ${formatInr(funds.utilizedMargin ?? 0)}` : `Scrips ${formatCompactNumber(instruments.scripMasterCount)}`}</span>
          </div>
          <TimestampBadge utc={funds?.capturedAtUtc ?? overview.generatedAtUtc} nowMs={nowMs} prefix={funds?.available ? 'Funds' : 'Config'} />
        </div>

        <div className="card kpi-card">
          <div className="kpi-top">
            <span className="kpi-label">Feeds & Dependencies</span>
            {health?.status === 'healthy' ? (
              <CheckCircle2 size={15} className="pos" />
            ) : (
              <XCircle size={15} className="warn" />
            )}
          </div>
          <div className="kpi-value" style={{ textTransform: 'capitalize' }}>
            {health?.status ?? 'Checking'}
          </div>
          <div className="kpi-meta">
            <span>Market: <strong className={feeds.marketFeedConnected ? 'pos' : 'warn'}>{feeds.marketFeedConnected ? 'UP' : 'DOWN'}</strong></span>
            <span>Orders: <strong className={feeds.orderFeedConnected ? 'pos' : 'warn'}>{feeds.orderFeedConnected ? 'UP' : 'DOWN'}</strong></span>
          </div>
          <TimestampBadge utc={health?.checkedAtUtc ?? overview.generatedAtUtc} nowMs={nowMs} prefix="Checked" />
        </div>
      </div>

      {/* Middle Infographics Row: Risk Gauges + VIX + Session Timeline */}
      <div className="grid-12">
        <div className="card span-5">
          <div className="card-header">
            <div>
              <h2 className="card-title"><ShieldCheck size={14} className="pos" /> Risk & Performance Gauges</h2>
              <div className="card-subtitle">Daily drawdown breaker, win rate & consecutive loss limits</div>
            </div>
            <TimestampBadge utc={overview.generatedAtUtc} nowMs={nowMs} prefix="Live" />
          </div>
          <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-around', gap: 12, flexWrap: 'wrap', padding: '6px 0' }}>
            <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 6 }}>
              <RadialGauge
                value={pnl.drawdownUsedPct}
                max={100}
                color={drawdownColor}
                centerLabel={`${pnl.drawdownUsedPct.toFixed(0)}%`}
                subLabel="DD Used"
              />
              <span className="mono muted" style={{ fontSize: 10.5 }}>
                {formatInr(pnl.drawdownUsedInr)} / {formatInr(pnl.maxDailyDrawdownInr)}
              </span>
            </div>

            <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 6 }}>
              <RadialGauge
                value={activity.winRatePct}
                max={100}
                color={activity.winRatePct >= 50 ? 'var(--green)' : activity.closedTradesCount === 0 ? 'var(--blue)' : 'var(--amber)'}
                centerLabel={activity.closedTradesCount > 0 ? `${activity.winRatePct.toFixed(0)}%` : '—'}
                subLabel="Win Rate"
              />
              <span className="mono muted" style={{ fontSize: 10.5 }}>
                {activity.closedTradesCount} closed trades
              </span>
            </div>
          </div>
          <div style={{ marginTop: 12, display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 12 }}>
            <div>
              <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 11, marginBottom: 5 }}>
                <span className="muted">Consecutive Losses</span>
                <span className="mono">{risk.consecutiveLosses} / {risk.maxConsecutiveLosses}</span>
              </div>
              <div className="step-dots">
                {Array.from({ length: Math.max(1, risk.maxConsecutiveLosses) }).map((_, i) => (
                  <div key={i} className={`step-dot ${i < risk.consecutiveLosses ? 'filled-red' : ''}`} />
                ))}
              </div>
            </div>
            <div>
              <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 11, marginBottom: 5 }}>
                <span className="muted">Open Position Slots</span>
                <span className="mono">{risk.openPositions} / {risk.maxOpenPositions}</span>
              </div>
              <div className="step-dots">
                {Array.from({ length: Math.max(1, risk.maxOpenPositions) }).map((_, i) => (
                  <div key={i} className={`step-dot ${i < risk.openPositions ? 'filled-green' : ''}`} />
                ))}
              </div>
            </div>
          </div>
        </div>

        <div className="card span-7" style={{ display: 'flex', flexDirection: 'column', gap: 18 }}>
          <div>
            <div className="card-header" style={{ marginBottom: 8 }}>
              <div>
                <h2 className="card-title"><Activity size={14} className="warn" /> India VIX Regime Meter</h2>
                <div className="card-subtitle">Volatility regime controls stop-loss widening and expiry selection</div>
              </div>
              <TimestampBadge utc={overview.generatedAtUtc} nowMs={nowMs} prefix="VIX" />
            </div>
            <VixRegimeMeter
              vix={vix.current}
              lowThreshold={vix.lowThreshold}
              highThreshold={vix.highThreshold}
              slope5Day={vix.slope5Day}
              regimeLabel={vix.regimeLabel}
            />
          </div>
          <div style={{ borderTop: '1px solid var(--border-subtle)', paddingTop: 14 }}>
            <MarketSessionTimeline istMinutesOfDay={istMin} sessionState={overview.sessionState} />
          </div>
        </div>
      </div>

      {/* Bottom Row: Proposal Status Donut + Latest Signal & AI Card */}
      <div className="grid-12">
        <div className="card span-5">
          <div className="card-header">
            <div>
              <h2 className="card-title"><ClipboardCheck size={14} className="info" /> Proposal Lifecycle Breakdown</h2>
              <div className="card-subtitle">Recent 50 trade proposals by HITL outcome</div>
            </div>
            <TimestampBadge utc={activity.latestProposalAtUtc} nowMs={nowMs} prefix="Latest" />
          </div>
          {proposalDonut.length === 0 ? (
            <div className="empty-state">
              <ClipboardCheck size={24} className="muted" />
              <span>No trade proposals recorded yet.</span>
            </div>
          ) : (
            <div style={{ display: 'flex', alignItems: 'center', gap: 14, flexWrap: 'wrap' }}>
              <div style={{ width: 170, height: 170 }}>
                <ResponsiveContainer width="100%" height="100%">
                  <PieChart>
                    <Pie
                      data={proposalDonut}
                      dataKey="value"
                      nameKey="name"
                      innerRadius={48}
                      outerRadius={74}
                      paddingAngle={2}
                      stroke="none"
                    >
                      {proposalDonut.map((entry) => (
                        <Cell key={entry.name} fill={STATUS_COLORS[entry.name] ?? '#64748b'} />
                      ))}
                    </Pie>
                    <Tooltip
                      contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }}
                    />
                  </PieChart>
                </ResponsiveContainer>
              </div>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 6, flex: 1, minWidth: 140 }}>
                {proposalDonut.map((entry) => (
                  <div key={entry.name} style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', fontSize: 12 }}>
                    <span style={{ display: 'flex', alignItems: 'center', gap: 7 }}>
                      <span style={{ width: 9, height: 9, borderRadius: 3, background: STATUS_COLORS[entry.name] ?? '#64748b' }} />
                      {entry.name}
                    </span>
                    <span className="mono">{entry.value}</span>
                  </div>
                ))}
              </div>
            </div>
          )}
        </div>

        <div className="card span-7">
          <div className="card-header">
            <div>
              <h2 className="card-title"><Brain size={14} className="info" /> Latest Strategy Signal & Intelligence</h2>
              <div className="card-subtitle">Most recent V-Squeeze evaluation and AI enrichment status</div>
            </div>
            <TimestampBadge utc={activity.latestSignalAtUtc} nowMs={nowMs} prefix="Signal" />
          </div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <div className="kv-item">
              <div className="kv-key">Latest Signal Outcome</div>
              <div className="kv-val" style={{ fontFamily: 'var(--font-sans)', fontSize: 13 }}>
                {activity.latestSignalSummary ?? 'No strategy signals logged yet (evaluates on closed 5-minute candles during active entry windows).'}
              </div>
            </div>
            <div className="kv-grid">
              <div className="kv-item">
                <div className="kv-key">AI Enrichment</div>
                <div className="kv-val">{services.aiEnabled ? services.aiModel : 'Fallback (No Key)'}</div>
              </div>
              <div className="kv-item">
                <div className="kv-key">Telegram HITL</div>
                <div className="kv-val">{services.telegramConfigured ? 'Connected' : 'Not Configured'}</div>
              </div>
              <div className="kv-item">
                <div className="kv-key">Active Underlying</div>
                <div className="kv-val">{instruments.primaryUnderlying}</div>
              </div>
            </div>
            <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
              <button className="btn btn-sm" onClick={() => onNavigate('market')}>Open Futures Chart</button>
              <button className="btn btn-sm" onClick={() => onNavigate('orders')}>Inspect Signal Logs</button>
              <button className="btn btn-sm" onClick={() => onNavigate('health')}>View All 8 Health Checks</button>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
};
