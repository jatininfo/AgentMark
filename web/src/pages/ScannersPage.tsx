import React, { useState } from 'react';
import { Cpu, Eye, Play, Plus, Radar, ShieldCheck, X, Zap } from 'lucide-react';
import { Bar, BarChart, Cell, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import {
  QUALITY_NAMES,
  RUN_STATUS_NAMES,
  STAGE_NAMES,
  enumLabel,
  type ScannerCandidateResult,
  type ScannerRunRecord,
  type ScannerSummaryItem,
  type StrategyDescriptorItem,
  type WatchlistDto,
} from '../typesUniversal';
import { formatInr, formatIstDateTime, formatPrice } from '../lib/format';
import { RadialGauge, TimestampBadge } from '../components/Infographics';
import { ExpandableCard } from '../components/ExpandableCard';
import { UnderlyingScoreBars } from '../components/UnderlyingScoreBars';
import { useUnderlyingScores } from '../hooks/useUnderlyingScores';

interface Props {
  scanners: ScannerSummaryItem[];
  strategies?: StrategyDescriptorItem[];
  watchlists: WatchlistDto[];
  lastRun?: ScannerRunRecord | null;
  nowMs: number;
  runningScannerId: string | null;
  takingCandidateId?: string | null;
  onRunScanner: (scannerId: string) => void;
  onToggleScanner: (scannerId: string, enabled: boolean) => void;
  onToggleStrategy?: (strategyId: string, enabled: boolean) => void;
  onInspectRun: (runId: string) => void;
  onAddToWatchlist: (watchlistId: string, candidate: ScannerCandidateResult, scannerId: string) => void;
  onTakeCall?: (candidate: ScannerCandidateResult, scannerId: string, forceApproval?: boolean) => void;
  generatedAtUtc?: string;
}

const statusBadgeClass = (s: string) =>
  s === 'Completed' ? 'green' : s === 'Partial' ? 'amber' : s === 'Failed' ? 'red' : s === 'Running' ? 'blue' : '';

export const ScannersPage: React.FC<Props> = ({
  scanners,
  strategies = [],
  watchlists,
  lastRun,
  nowMs,
  runningScannerId,
  takingCandidateId,
  onRunScanner,
  onToggleScanner,
  onToggleStrategy,
  onInspectRun,
  onAddToWatchlist,
  onTakeCall,
  generatedAtUtc,
}) => {
  const [categoryFilter, setCategoryFilter] = useState('All');
  const [selectedCandidate, setSelectedCandidate] = useState<ScannerCandidateResult | null>(null);
  const [targetWatchlistId, setTargetWatchlistId] = useState<string>('');

  const categories = ['All', ...Array.from(new Set(scanners.map((s) => s.category)))];
  const filtered = categoryFilter === 'All' ? scanners : scanners.filter((s) => s.category === categoryFilter);
  const { getScore } = useUnderlyingScores((lastRun?.candidates ?? []).map((c) => c.symbol));

  const selectedScoreBars = selectedCandidate
    ? [
        { k: 'Technical', v: selectedCandidate.score.technicalScore, color: '#38bdf8' },
        { k: 'Fundamental', v: selectedCandidate.score.fundamentalScore, color: '#10b981' },
        { k: 'Sentiment', v: selectedCandidate.score.sentimentScore, color: '#f59e0b' },
        { k: 'Volume', v: selectedCandidate.score.volumeScore, color: '#14b8a6' },
        { k: 'Liquidity', v: selectedCandidate.score.liquidityScore, color: '#60a5fa' },
      ]
    : [];

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {/* Plug-and-Play Strategies Section */}
      {strategies.length > 0 && (
        <div className="card" style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
          <div className="card-header" style={{ flexWrap: 'wrap', gap: 8 }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
              <Cpu size={15} className="pos" />
              <strong>{strategies.length} Plug-and-Play Strategies</strong>
              <span className="badge green">
                {strategies.filter((st) => st.enabled).length} ENABLED
              </span>
              <span className="badge blue">AI SCORED PIPELINE</span>
            </div>
            <div className="card-subtitle">
              Enable or disable modular candle strategies in real time — all signals route through AI Scoring &amp; Risk Gate
            </div>
          </div>
          <div className="grid-kpi" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(290px, 1fr))' }}>
            {strategies.map((st) => (
              <div
                key={st.strategyId}
                className="card"
                style={{
                  display: 'flex',
                  flexDirection: 'column',
                  gap: 8,
                  background: 'var(--bg-subtle)',
                  borderColor: st.enabled ? 'rgba(16, 185, 129, 0.35)' : 'var(--border-subtle)',
                }}
              >
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', gap: 8 }}>
                  <div>
                    <div style={{ display: 'flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
                      <span className="badge blue">{st.category}</span>
                      <span className="mono muted" style={{ fontSize: 10.5 }}>v{st.version} · {String(st.timeframe)}</span>
                    </div>
                    <h3 style={{ margin: '6px 0 2px', fontSize: 14, fontWeight: 700 }}>{st.displayName}</h3>
                    <div className="mono muted" style={{ fontSize: 10.5 }}>{st.strategyId}</div>
                  </div>
                  {onToggleStrategy && (
                    <button
                      type="button"
                      className={`btn btn-sm ${st.enabled ? 'btn-primary' : ''}`}
                      onClick={() => onToggleStrategy(st.strategyId, !st.enabled)}
                      title="Enable or disable this strategy on closed candles"
                    >
                      {st.enabled ? 'ON' : 'OFF'}
                    </button>
                  )}
                </div>
                <div style={{ fontSize: 12, color: 'var(--text-secondary)', flex: 1 }}>{st.description}</div>
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', fontSize: 11, paddingTop: 6, borderTop: '1px solid var(--border-subtle)' }}>
                  <span className="mono">Signals today: <strong>{st.signalsGeneratedToday}</strong></span>
                  <span className="muted" style={{ maxWidth: 180, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={st.lastOutcomeReason ?? undefined}>
                    {st.lastOutcomeReason ?? 'Awaiting closed candle'}
                  </span>
                </div>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Header & Category Filter */}
      <div className="card" style={{ padding: '12px 16px' }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
            <Radar size={15} className="info" />
            <strong>{scanners.length} Independent Scanners</strong>
            <span className="badge blue">RECOMMENDATIONS ONLY</span>
            <TimestampBadge utc={generatedAtUtc} nowMs={nowMs} />
          </div>
          <div className="segmented" style={{ flexWrap: 'wrap' }}>
            {categories.map((cat) => (
              <button key={cat} className={`seg-btn ${categoryFilter === cat ? 'active' : ''}`} onClick={() => setCategoryFilter(cat)}>
                {cat}
              </button>
            ))}
          </div>
        </div>
      </div>

      {/* Scanner Cards Grid */}
      <div className="grid-kpi" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(290px, 1fr))' }}>
        {filtered.map((s) => {
          const isBusy = runningScannerId === s.scannerId;
          const lastStatus = s.lastRun?.status;
          return (
            <div key={s.scannerId} className="card" style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', gap: 8 }}>
                <div>
                  <div style={{ display: 'flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
                    <span className="badge blue">{s.category}</span>
                    <span className="mono muted" style={{ fontSize: 10.5 }}>v{s.ruleVersion}</span>
                  </div>
                  <h3 style={{ margin: '6px 0 2px', fontSize: 14, fontWeight: 700 }}>{s.displayName}</h3>
                </div>
                <button
                  className={`btn btn-sm ${s.enabled ? 'btn-primary' : ''}`}
                  onClick={() => onToggleScanner(s.scannerId, !s.enabled)}
                  title="Toggle scheduled execution"
                >
                  {s.enabled ? 'ON' : 'OFF'}
                </button>
              </div>
              <div style={{ fontSize: 12, color: 'var(--text-secondary)', flex: 1 }}>{s.description}</div>
              <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>
                Schedule: <strong style={{ color: 'var(--text-secondary)' }}>{s.scheduleDescription}</strong>
              </div>
              {s.lastRun ? (
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', fontSize: 11.5, paddingTop: 6, borderTop: '1px solid var(--border-subtle)' }}>
                  <span className={`badge ${statusBadgeClass(lastStatus ?? '')}`}>{lastStatus}</span>
                  <span className="mono">{s.lastRun.candidatesFound} found / {s.lastRun.candidatesRejected} rej</span>
                </div>
              ) : (
                <div style={{ fontSize: 11.5, color: 'var(--text-dim)', paddingTop: 6, borderTop: '1px solid var(--border-subtle)' }}>No run executed yet</div>
              )}
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                <TimestampBadge utc={s.lastRun?.completedAtUtc} nowMs={nowMs} prefix="Last" />
                <div style={{ display: 'flex', gap: 6 }}>
                  {s.lastRun && (
                    <button className="btn btn-sm" onClick={() => onInspectRun(s.lastRun!.runId)}>
                      <Eye size={12} /> View
                    </button>
                  )}
                  <button className="btn btn-sm btn-amber" disabled={isBusy} onClick={() => onRunScanner(s.scannerId)}>
                    <Play size={12} /> {isBusy ? 'Running…' : 'Run'}
                  </button>
                </div>
              </div>
            </div>
          );
        })}
      </div>

      {/* Selected Run Details */}
      {lastRun && (
        <ExpandableCard
          title={`Run Results: ${lastRun.displayName} (${enumLabel(lastRun.status, RUN_STATUS_NAMES)})`}
          subtitle={`Session ${lastRun.sessionDateIst} · Trigger: ${lastRun.triggerSource} · Found ${lastRun.candidatesFound} · Rejected ${lastRun.candidatesRejected} · Trace ${lastRun.traceId}`}
          actions={<TimestampBadge utc={lastRun.completedAtUtc} nowMs={nowMs} prefix="Completed" />}
        >
          {() => (
            <>
              {lastRun.dataQualityIssues.length > 0 && (
                <div style={{ display: 'flex', flexDirection: 'column', gap: 6, marginBottom: 12 }}>
                  {lastRun.dataQualityIssues.map((q, i) => (
                    <div key={i} className="banner warn" style={{ padding: '8px 12px', fontSize: 12 }}>
                      <span>
                        <strong>{q.dataset}</strong> [{enumLabel(q.status, QUALITY_NAMES)}]: {q.reason}
                      </span>
                    </div>
                  ))}
                </div>
              )}

              {lastRun.candidates.length === 0 ? (
                <div className="empty-state">No actionable candidates generated in this run. Missing or stale data never triggers fake signals.</div>
              ) : (
                <div className="table-wrap">
                  <table className="data-table">
                    <thead>
                      <tr>
                        <th>Symbol</th>
                        <th>Direction</th>
                        <th className="num">Price / SL / T1</th>
                        <th className="num">Score (Cov%)</th>
                        <th>Decision</th>
                        <th>Stage</th>
                        <th>Quality</th>
                        <th>Timestamp (IST)</th>
                        <th className="center">Detail</th>
                      </tr>
                    </thead>
                    <tbody>
                      {lastRun.candidates.map((c) => (
                        <tr key={c.candidateId}>
                          <td className="mono" style={{ color: 'var(--text-primary)' }}>
                            <div>{c.symbol}</div>
                            <div style={{ marginTop: 3 }}>
                              <UnderlyingScoreBars score={getScore(c.symbol)} compact />
                            </div>
                          </td>
                          <td><span className={`badge ${c.direction.includes('LONG') || c.direction.includes('BULL') ? 'green' : c.direction.includes('SHORT') || c.direction.includes('BEAR') ? 'red' : 'blue'}`}>{c.direction}</span></td>
                          <td className="num mono">
                            {c.referencePrice !== null ? `₹${c.referencePrice.toFixed(1)}` : '—'} / {c.stopLoss !== null ? `₹${c.stopLoss.toFixed(1)}` : '—'} / {c.target1 !== null ? `₹${c.target1.toFixed(1)}` : '—'}
                          </td>
                          <td className="num mono">{c.score.combinedScore.toFixed(1)} ({c.score.dataCoveragePct.toFixed(0)}%)</td>
                          <td><span className={`badge ${c.tradeDecision === 'CONFIRMED_TRADE_CANDIDATE' ? 'green' : c.tradeDecision === 'NO_TRADE' ? 'red' : 'amber'}`}>{c.tradeDecision}</span></td>
                          <td><span className="badge">{enumLabel(c.stage, STAGE_NAMES)}</span></td>
                          <td><span className={`badge ${enumLabel(c.quality, QUALITY_NAMES) === 'Valid' ? 'green' : 'amber'}`}>{enumLabel(c.quality, QUALITY_NAMES)}</span></td>
                          <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(c.dataTimestampUtc)}</td>
                          <td className="center" style={{ display: 'flex', gap: 6, justifyContent: 'center' }}>
                            {onTakeCall && c.referencePrice !== null && c.stopLoss !== null && c.target1 !== null && (
                              <button
                                className="btn btn-sm btn-primary"
                                disabled={takingCandidateId === c.candidateId}
                                onClick={() => onTakeCall(c, lastRun?.scannerId ?? 'SCANNER', false)}
                                title="Take call (auto-executes if Auto-Execute is ON, otherwise queues for Telegram & Dashboard approval)"
                              >
                                <Zap size={12} /> {takingCandidateId === c.candidateId ? 'Working…' : 'Take Call'}
                              </button>
                            )}
                            <button className="btn btn-sm" onClick={() => setSelectedCandidate(c)}>Inspect</button>
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </>
          )}
        </ExpandableCard>
      )}

      {/* Candidate Details Modal */}
      {selectedCandidate && (
        <div className="modal-backdrop" onClick={() => setSelectedCandidate(null)}>
          <div className="modal" style={{ maxWidth: 620, maxHeight: '90vh', overflowY: 'auto' }} onClick={(e) => e.stopPropagation()}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
              <div>
                <h3 className="mono">{selectedCandidate.symbol} — {selectedCandidate.direction}</h3>
                <p style={{ fontSize: 12 }}>{selectedCandidate.provider} · {enumLabel(selectedCandidate.quality, QUALITY_NAMES)} · {formatIstDateTime(selectedCandidate.dataTimestampUtc)}</p>
              </div>
              <button className="btn btn-sm" onClick={() => setSelectedCandidate(null)}><X size={14} /></button>
            </div>

            <div style={{ display: 'flex', alignItems: 'center', gap: 18, flexWrap: 'wrap' }}>
              <RadialGauge
                value={selectedCandidate.score.combinedScore}
                max={100}
                size={96}
                strokeWidth={8}
                color={selectedCandidate.score.combinedScore >= 70 ? 'var(--green)' : selectedCandidate.score.combinedScore >= 50 ? 'var(--amber)' : 'var(--red)'}
                centerLabel={selectedCandidate.score.combinedScore.toFixed(0)}
                subLabel="Score"
              />
              <div style={{ flex: 1, minWidth: 200, height: 150 }}>
                <ResponsiveContainer width="100%" height="100%">
                  <BarChart data={selectedScoreBars} layout="vertical">
                    <XAxis type="number" stroke="#64748b" fontSize={10} />
                    <YAxis type="category" dataKey="k" stroke="#94a3b8" fontSize={10} width={85} />
                    <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                    <Bar dataKey="v" radius={[0, 4, 4, 0]}>
                      {selectedScoreBars.map((b) => <Cell key={b.k} fill={b.color} />)}
                    </Bar>
                  </BarChart>
                </ResponsiveContainer>
              </div>
            </div>

            <div className="kv-item">
              <div className="kv-key">Explanation</div>
              <div style={{ fontSize: 12.5, marginTop: 4 }}>{selectedCandidate.explanation}</div>
            </div>

            {selectedCandidate.risk && (
              <div className="kv-item">
                <div className="kv-key" style={{ display: 'flex', gap: 5, alignItems: 'center' }}><ShieldCheck size={12} className="pos" /> Unified Central Risk Engine ({selectedCandidate.risk.riskConfigVersion})</div>
                <div className="kv-grid" style={{ marginTop: 6 }}>
                  <div><span className="muted">Decision:</span> <strong className="mono">{selectedCandidate.risk.decision}</strong></div>
                  <div><span className="muted">Total Risk:</span> <strong className="mono">{formatInr(selectedCandidate.risk.totalRiskInr)} / {formatInr(selectedCandidate.risk.maxAllowedLossInr)}</strong></div>
                  <div><span className="muted">Lot Size:</span> <strong className="mono">{selectedCandidate.risk.lotSize} × {selectedCandidate.risk.recommendedLots}</strong></div>
                  <div><span className="muted">R:R Ratio:</span> <strong className="mono">1:{selectedCandidate.risk.rewardRiskRatio.toFixed(2)}</strong></div>
                </div>
                {selectedCandidate.risk.rejectionReasons.length > 0 && (
                  <div className="neg" style={{ fontSize: 11.5, marginTop: 6 }}>{selectedCandidate.risk.rejectionReasons.join(' · ')}</div>
                )}
              </div>
            )}

            <div className="grid-2">
              <div className="kv-item">
                <div className="kv-key">Evidence</div>
                <ul style={{ margin: '6px 0 0', paddingLeft: 16, fontSize: 12 }}>
                  {selectedCandidate.evidence.length ? selectedCandidate.evidence.map((e, i) => <li key={i}>{e}</li>) : <li>None recorded</li>}
                </ul>
              </div>
              <div className="kv-item">
                <div className="kv-key">Invalidation & Missing</div>
                <ul style={{ margin: '6px 0 0', paddingLeft: 16, fontSize: 12 }}>
                  {selectedCandidate.invalidationConditions.map((e, i) => <li key={i}>{e}</li>)}
                  {selectedCandidate.missingFields.map((m, i) => <li key={`m-${i}`} className="warn">Missing: {m}</li>)}
                </ul>
              </div>
            </div>

            {onTakeCall && selectedCandidate.referencePrice !== null && selectedCandidate.stopLoss !== null && selectedCandidate.target1 !== null && (
              <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center', paddingTop: 8, borderTop: '1px solid var(--border-subtle)' }}>
                <button
                  className="btn btn-primary"
                  disabled={takingCandidateId === selectedCandidate.candidateId}
                  onClick={() => {
                    onTakeCall(selectedCandidate, lastRun?.scannerId ?? 'SCANNER', false);
                    setSelectedCandidate(null);
                  }}
                >
                  <Zap size={13} /> Take Call (Per Setting)
                </button>
                <button
                  className="btn"
                  disabled={takingCandidateId === selectedCandidate.candidateId}
                  onClick={() => {
                    onTakeCall(selectedCandidate, lastRun?.scannerId ?? 'SCANNER', true);
                    setSelectedCandidate(null);
                  }}
                >
                  <ShieldCheck size={13} /> Ask Approval (Telegram + UI)
                </button>
              </div>
            )}

            {watchlists.length > 0 && selectedCandidate.referencePrice !== null && (
              <div style={{ display: 'flex', gap: 8, alignItems: 'center', paddingTop: 8, borderTop: '1px solid var(--border-subtle)' }}>
                <select className="input" value={targetWatchlistId || watchlists[0].watchlistId} onChange={(e) => setTargetWatchlistId(e.target.value)}>
                  {watchlists.map((w) => <option key={w.watchlistId} value={w.watchlistId}>{w.name}</option>)}
                </select>
                <button
                  className="btn btn-primary"
                  onClick={() => {
                    onAddToWatchlist(targetWatchlistId || watchlists[0].watchlistId, selectedCandidate, lastRun?.scannerId ?? 'SCANNER');
                    setSelectedCandidate(null);
                  }}
                >
                  <Plus size={13} /> Track (₹{formatPrice(selectedCandidate.referencePrice)})
                </button>
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
};
