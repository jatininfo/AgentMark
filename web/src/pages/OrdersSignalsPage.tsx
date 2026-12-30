import React, { useState } from 'react';
import { Receipt, Radar } from 'lucide-react';
import {
  Bar,
  BarChart,
  Cell,
  Pie,
  PieChart,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { OrdersResponse, SignalsResponse } from '../types';
import { formatIstDateTime, formatPrice } from '../lib/format';
import { TimestampBadge } from '../components/Infographics';
import { ExpandableCard } from '../components/ExpandableCard';
import { UnderlyingScoreBars } from '../components/UnderlyingScoreBars';
import { useUnderlyingScores } from '../hooks/useUnderlyingScores';

interface Props {
  orders?: OrdersResponse;
  signals?: SignalsResponse;
  nowMs: number;
}

const ORDER_BADGE: Record<string, string> = {
  Traded: 'green',
  PartTraded: 'blue',
  Pending: 'amber',
  Transit: 'amber',
  Rejected: 'red',
  Cancelled: '',
  Expired: '',
};

export const OrdersSignalsPage: React.FC<Props> = ({ orders, signals, nowMs }) => {
  const [signalFilter, setSignalFilter] = useState<'all' | 'passed' | 'blocked'>('all');
  const [gateFilter, setGateFilter] = useState<string>('all');

  const gates = ['all', ...(signals?.summary.gateBreakdown ?? []).map((g) => g.gate)];
  const { getScore } = useUnderlyingScores((signals?.items ?? []).map((s) => s.underlying));

  const signalItems = (signals?.items ?? []).filter((s) => {
    if (signalFilter === 'passed' && !s.passedFilters) return false;
    if (signalFilter === 'blocked' && s.passedFilters) return false;
    if (gateFilter !== 'all' && (s.gateStage ?? '').toUpperCase() !== gateFilter.toUpperCase()) return false;
    return true;
  });

  const signalDonut = signals?.summary.total
    ? [
        { name: 'Passed', value: signals.summary.passedCount, color: '#10b981' },
        { name: 'Blocked', value: signals.summary.blockedCount, color: '#f59e0b' },
      ].filter((d) => d.value > 0)
    : [];

  const orderStatusData = Object.entries(orders?.statusBreakdown ?? {}).map(([status, count]) => ({
    status,
    count,
  }));

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {(orders?.dbError || signals?.dbError) && (
        <div className="banner warn">PostgreSQL query warning: {orders?.dbError || signals?.dbError}</div>
      )}
      {orders?.brokerError && (
        <div className="banner warn">DhanHQ live order book fetch failed: {orders.brokerError}</div>
      )}

      {/* Infographics Row */}
      <div className="grid-12">
        <div className="card span-5">
          <div className="card-header">
            <div>
              <h2 className="card-title"><Radar size={14} className="info" /> Signal Filter Pass Rate</h2>
              <div className="card-subtitle">
                Avg RVOL: <strong className="mono">{signals?.summary.avgRvol?.toFixed(2) ?? '0.00'}x</strong> · Pass rate:{' '}
                <strong className="mono">{signals?.summary.passRatePct?.toFixed(1) ?? '0.0'}%</strong>
              </div>
            </div>
            <TimestampBadge utc={signals?.generatedAtUtc} nowMs={nowMs} />
          </div>
          {signalDonut.length === 0 ? (
            <div className="empty-state">No strategy signals logged yet.</div>
          ) : (
            <div style={{ display: 'flex', alignItems: 'center', gap: 14 }}>
              <div style={{ width: 150, height: 150 }}>
                <ResponsiveContainer width="100%" height="100%">
                  <PieChart>
                    <Pie data={signalDonut} dataKey="value" innerRadius={42} outerRadius={66} paddingAngle={2} stroke="none">
                      {signalDonut.map((e) => <Cell key={e.name} fill={e.color} />)}
                    </Pie>
                    <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                  </PieChart>
                </ResponsiveContainer>
              </div>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 8, fontSize: 12.5 }}>
                <div><span className="pos">●</span> Passed: <strong className="mono">{signals?.summary.passedCount ?? 0}</strong></div>
                <div><span className="warn">●</span> Filtered/Blocked: <strong className="mono">{signals?.summary.blockedCount ?? 0}</strong></div>
                <div className="muted">Total Logged: <strong className="mono">{signals?.summary.total ?? 0}</strong></div>
              </div>
            </div>
          )}
        </div>

        <div className="card span-7">
          <div className="card-header">
            <div>
              <h2 className="card-title">Top Signal Outcomes / Filter Reasons</h2>
              <div className="card-subtitle">Why signals passed or were rejected by V-Squeeze / Risk filters</div>
            </div>
            <TimestampBadge utc={signals?.generatedAtUtc} nowMs={nowMs} />
          </div>
          {!signals?.summary.topReasons.length ? (
            <div className="empty-state">No outcome reasons recorded yet.</div>
          ) : (
            <div style={{ width: '100%', height: 180 }}>
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={signals.summary.topReasons} layout="vertical" margin={{ left: 10, right: 16 }}>
                  <XAxis type="number" stroke="#64748b" fontSize={11} allowDecimals={false} />
                  <YAxis type="category" dataKey="reason" stroke="#94a3b8" fontSize={10.5} width={190} />
                  <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                  <Bar dataKey="count" radius={[0, 4, 4, 0]}>
                    {signals.summary.topReasons.map((r, i) => (
                      <Cell key={i} fill={r.passed ? '#10b981' : '#f59e0b'} />
                    ))}
                  </Bar>
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>
      </div>

      {/* Live Broker Order Book (only when LIVE & populated) */}
      {orders && orders.brokerOrders.length > 0 && (
        <ExpandableCard
          title={<><Receipt size={14} className="pos" /> Live DhanHQ Order Book ({orders.brokerOrders.length})</>}
          subtitle="Direct broker order state"
          actions={<TimestampBadge utc={orders.generatedAtUtc} nowMs={nowMs} />}
        >
          {() => (
            <div className="table-wrap">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Broker Order ID</th>
                    <th>Security</th>
                    <th>Side</th>
                    <th>Status</th>
                    <th className="num">Filled / Rem</th>
                    <th className="num">Avg Price</th>
                    <th>Updated (IST)</th>
                    <th>Reason</th>
                  </tr>
                </thead>
                <tbody>
                  {orders.brokerOrders.map((o) => (
                    <tr key={o.brokerOrderId}>
                      <td className="mono">{o.brokerOrderId}</td>
                      <td className="mono">{o.securityId}</td>
                      <td><span className={`badge ${o.side === 'Buy' ? 'green' : 'red'}`}>{o.side}</span></td>
                      <td><span className={`badge ${ORDER_BADGE[o.status] ?? ''}`}>{o.status}</span></td>
                      <td className="num mono">{o.filledQuantity} / {o.remainingQuantity}</td>
                      <td className="num mono">₹{o.averageTradedPrice.toFixed(2)}</td>
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(o.updatedAtUtc)}</td>
                      <td>{o.rejectionReason ?? '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </ExpandableCard>
      )}

      {/* Order Audit Log */}
      <ExpandableCard
        title={<><Receipt size={14} className="info" /> Order Audit Log ({orders?.auditLogs.length ?? 0})</>}
        subtitle={`Persisted PostgreSQL audit trail (${orders?.executionMode ?? 'PAPER'} mode)`}
        actions={
          <>
            {orderStatusData.map((d) => (
              <span key={d.status} className={`badge ${ORDER_BADGE[d.status] ?? ''}`}>{d.status}: {d.count}</span>
            ))}
            <TimestampBadge utc={orders?.generatedAtUtc} nowMs={nowMs} />
          </>
        }
      >
        {() =>
          !orders?.auditLogs.length ? (
            <div className="empty-state">No order audit entries logged yet.</div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Mode</th>
                    <th>Side</th>
                    <th>Symbol</th>
                    <th>Type</th>
                    <th className="num">Qty</th>
                    <th className="num">Req / Fill</th>
                    <th>Status</th>
                    <th>Correlation ID</th>
                    <th>Created (IST)</th>
                    <th>Error</th>
                  </tr>
                </thead>
                <tbody>
                  {orders.auditLogs.map((a) => (
                    <tr key={a.auditId}>
                      <td><span className={`badge ${a.executionMode === 'LIVE' ? 'red' : 'blue'}`}>{a.executionMode}</span></td>
                      <td><span className={`badge ${a.side === 'Buy' ? 'green' : 'red'}`}>{a.side}</span></td>
                      <td className="mono" style={{ color: 'var(--text-primary)' }}>{a.tradingSymbol}</td>
                      <td className="mono">{a.orderType}</td>
                      <td className="num mono">{a.quantity}</td>
                      <td className="num mono">₹{a.requestedPrice.toFixed(2)} / {a.fillPrice !== null ? `₹${a.fillPrice.toFixed(2)}` : '—'}</td>
                      <td><span className={`badge ${ORDER_BADGE[a.status] ?? ''}`}>{a.status}</span></td>
                      <td className="mono" style={{ fontSize: 11 }}>{a.correlationId}</td>
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(a.createdAtUtc)}</td>
                      <td style={{ maxWidth: 200 }}>{a.errorMessage ?? '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )
        }
      </ExpandableCard>

      {/* Strategy Signal Log */}
      <ExpandableCard
        title={<><Radar size={14} className="info" /> Strategy Signal Log ({signalItems.length})</>}
        subtitle="Every evaluation & scanner signal recorded in PostgreSQL with gate stage, RVOL, VIX, VWAP & squeeze bars"
        actions={
          <>
            {gates.length > 1 && (
              <select className="input" style={{ width: 150 }} value={gateFilter} onChange={(e) => setGateFilter(e.target.value)}>
                {gates.map((g) => (
                  <option key={g} value={g}>{g === 'all' ? 'All Gates' : g}</option>
                ))}
              </select>
            )}
            <div className="segmented">
              <button className={`seg-btn ${signalFilter === 'all' ? 'active' : ''}`} onClick={() => setSignalFilter('all')}>All</button>
              <button className={`seg-btn ${signalFilter === 'passed' ? 'active' : ''}`} onClick={() => setSignalFilter('passed')}>Passed</button>
              <button className={`seg-btn ${signalFilter === 'blocked' ? 'active' : ''}`} onClick={() => setSignalFilter('blocked')}>Blocked</button>
            </div>
            <TimestampBadge utc={signals?.generatedAtUtc} nowMs={nowMs} />
          </>
        }
      >
        {(isFullscreen) =>
          signalItems.length === 0 ? (
            <div className="empty-state">No strategy signals match this filter.</div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Strategy / Underlying</th>
                    <th>Dir</th>
                    <th>Gate</th>
                    <th className="num">Execute / SL / Target (R:R)</th>
                    <th className="num">RVOL</th>
                    <th className="num">VIX (5D)</th>
                    {isFullscreen && <th className="num">VWAP / EMA20 / Sqz</th>}
                    <th>Filter</th>
                    <th>Outcome Reason</th>
                    <th>Recorded (IST)</th>
                  </tr>
                </thead>
                <tbody>
                  {signalItems.map((s) => {
                    const execPx = s.executePrice && s.executePrice > 0 ? s.executePrice : s.futuresPrice;
                    const hasLevels = Boolean((s.stopLossPrice && s.stopLossPrice > 0) || (s.targetPrice && s.targetPrice > 0));
                    return (
                    <tr key={s.logId}>
                      <td>
                        <div className="mono" style={{ color: 'var(--text-primary)' }}>{s.underlying}</div>
                        <div className="muted" style={{ fontSize: 10.5 }}>{s.strategyName}</div>
                        <div style={{ marginTop: 3 }}>
                          <UnderlyingScoreBars score={getScore(s.underlying)} compact />
                        </div>
                      </td>
                      <td><span className={`badge ${s.direction === 'LongCE' ? 'green' : 'red'}`}>{s.direction}</span></td>
                      <td><span className={`badge ${s.gateStage === 'PASSED' ? 'green' : s.gateStage === 'SCANNER' ? 'blue' : 'amber'}`}>{s.gateStage ?? 'SIGNAL'}</span></td>
                      <td className="num mono" style={{ fontSize: 11.5 }}>
                        <span style={{ color: 'var(--text-primary)', fontWeight: 600 }}>₹{formatPrice(execPx)}</span>
                        {hasLevels && (
                          <div style={{ fontSize: 10.5 }}>
                            <span className="neg">SL ₹{formatPrice(s.stopLossPrice)}</span>
                            {' · '}
                            <span className="pos">T ₹{formatPrice(s.targetPrice)}</span>
                            {s.riskRewardRatio ? <span className="muted"> ({`1:${s.riskRewardRatio.toFixed(1)}`})</span> : null}
                          </div>
                        )}
                      </td>
                      <td className={`num mono ${s.rvol >= 2.2 ? 'pos' : s.rvol >= 1.8 ? 'warn' : ''}`}>{s.rvol.toFixed(2)}x</td>
                      <td className="num mono">{s.vix.toFixed(2)} ({s.vix5DaySlope >= 0 ? '+' : ''}{s.vix5DaySlope.toFixed(2)})</td>
                      {isFullscreen && (
                        <td className="num mono" style={{ fontSize: 11 }}>
                          {s.sessionVwap ? `₹${s.sessionVwap.toFixed(1)}` : '—'} / {s.ema20 ? `₹${s.ema20.toFixed(1)}` : '—'} / {s.squeezeBarsCount ?? 0}b
                        </td>
                      )}
                      <td><span className={`badge ${s.passedFilters ? 'green' : 'amber'}`}>{s.passedFilters ? 'PASS' : 'FILTERED'}</span></td>
                      <td style={{ maxWidth: 320 }}>{s.outcomeReason}</td>
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(s.recordedAtUtc)}</td>
                    </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )
        }
      </ExpandableCard>
    </div>
  );
};
