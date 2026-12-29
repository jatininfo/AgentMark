import React from 'react';
import { CheckCircle2, HeartPulse, RefreshCw, Settings2, Wallet, XCircle, AlertTriangle, MinusCircle } from 'lucide-react';
import { Bar, BarChart, Cell, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import type { ConfigResponse, FundsResponse, HealthResponse } from '../types';
import { formatInr } from '../lib/format';
import { TimestampBadge } from '../components/Infographics';

interface Props {
  health?: HealthResponse;
  funds?: FundsResponse;
  config?: ConfigResponse;
  nowMs: number;
  busyAction: string | null;
  onRefreshHealth: () => void;
  onRefreshFunds: () => void;
}

const renderStatusIcon = (status: string) => {
  if (status === 'healthy') return <CheckCircle2 size={16} className="pos" />;
  if (status === 'unhealthy') return <XCircle size={16} className="neg" />;
  if (status === 'degraded') return <AlertTriangle size={16} className="warn" />;
  return <MinusCircle size={16} className="muted" />;
};

const statusColor = (status: string) =>
  status === 'healthy' ? '#10b981' : status === 'unhealthy' ? '#ef4444' : status === 'degraded' ? '#f59e0b' : '#64748b';

const renderConfigSection = (title: string, obj: Record<string, unknown> | undefined) => {
  if (!obj) return null;
  return (
    <div style={{ marginTop: 14 }}>
      <h3 style={{ margin: '0 0 8px', fontSize: 12, fontWeight: 600, color: 'var(--text-secondary)', textTransform: 'uppercase', letterSpacing: '0.06em' }}>
        {title}
      </h3>
      <div className="kv-grid">
        {Object.entries(obj).map(([k, v]) => {
          const display = Array.isArray(v) ? v.join(', ') : typeof v === 'boolean' ? (v ? 'true' : 'false') : String(v ?? '—');
          return (
            <div key={k} className="kv-item">
              <div className="kv-key">{k}</div>
              <div className="kv-val">{display}</div>
            </div>
          );
        })}
      </div>
    </div>
  );
};

export const HealthConfigPage: React.FC<Props> = ({
  health,
  funds,
  config,
  nowMs,
  busyAction,
  onRefreshHealth,
  onRefreshFunds,
}) => {
  const deps = health?.dependencies ?? [];
  const latencyChart = deps
    .filter((d) => d.latencyMs !== null && d.latencyMs !== undefined)
    .map((d) => ({ name: d.name, latencyMs: d.latencyMs as number, status: d.status }));

  const healthyCount = deps.filter((d) => d.status === 'healthy').length;

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {/* Overall Health Card */}
      <div className="card">
        <div className="card-header" style={{ flexWrap: 'wrap' }}>
          <div>
            <h2 className="card-title">
              <HeartPulse size={15} className={health?.status === 'healthy' ? 'pos' : health?.status === 'unhealthy' ? 'neg' : 'warn'} />
              All Dependency Health Checks ({healthyCount}/{deps.length} Healthy)
            </h2>
            <div className="card-subtitle">
              Overall status: <strong style={{ textTransform: 'uppercase' }}>{health?.status ?? 'checking'}</strong> · Mode: {health?.executionMode ?? '—'}
            </div>
          </div>
          <div style={{ display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap' }}>
            <TimestampBadge utc={health?.checkedAtUtc} nowMs={nowMs} prefix="Checked" staleAfterSec={60} />
            <button className="btn btn-sm" disabled={busyAction !== null} onClick={onRefreshHealth}>
              <RefreshCw size={12} /> {busyAction === 'health' ? 'Checking…' : 'Force Refresh (Bypass Cache)'}
            </button>
          </div>
        </div>

        <div className="grid-kpi" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))' }}>
          {deps.map((d) => (
            <div
              key={d.name}
              style={{
                padding: 13,
                borderRadius: 10,
                background: 'var(--bg-subtle)',
                border: '1px solid var(--border-subtle)',
                display: 'flex',
                flexDirection: 'column',
                gap: 6,
              }}
            >
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                  {renderStatusIcon(d.status)}
                  <span className="mono" style={{ fontWeight: 600, color: 'var(--text-primary)' }}>{d.name}</span>
                </div>
                <div style={{ display: 'flex', gap: 5 }}>
                  {d.critical && <span className="badge red">CRITICAL</span>}
                  {d.latencyMs !== null && <span className="badge blue mono">{d.latencyMs} ms</span>}
                </div>
              </div>
              <div style={{ fontSize: 12, color: 'var(--text-secondary)', wordBreak: 'break-word' }}>{d.detail}</div>
            </div>
          ))}
        </div>
      </div>

      {/* Latency Bar Chart & DhanHQ Funds */}
      <div className="grid-12">
        <div className="card span-7">
          <div className="card-header">
            <div>
              <h2 className="card-title">Dependency Probe Latency (ms)</h2>
              <div className="card-subtitle">Live round-trip response times for active integrations</div>
            </div>
            <TimestampBadge utc={health?.checkedAtUtc} nowMs={nowMs} />
          </div>
          {latencyChart.length === 0 ? (
            <div className="empty-state">No active latency probes reported yet.</div>
          ) : (
            <div style={{ width: '100%', height: 220 }}>
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={latencyChart} layout="vertical" margin={{ left: 10, right: 20 }}>
                  <XAxis type="number" stroke="#64748b" fontSize={11} unit=" ms" />
                  <YAxis type="category" dataKey="name" stroke="#94a3b8" fontSize={11} width={110} />
                  <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                  <Bar dataKey="latencyMs" name="Latency (ms)" radius={[0, 5, 5, 0]}>
                    {latencyChart.map((d) => <Cell key={d.name} fill={statusColor(d.status)} />)}
                  </Bar>
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>

        <div className="card span-5">
          <div className="card-header">
            <div>
              <h2 className="card-title"><Wallet size={14} className="pos" /> DhanHQ Funds & Margin</h2>
              <div className="card-subtitle">Cached 15s to protect broker API limits</div>
            </div>
            <button className="btn btn-sm" disabled={busyAction !== null} onClick={onRefreshFunds}>
              <RefreshCw size={12} /> Refresh
            </button>
          </div>
          {!funds?.available ? (
            <div className="empty-state">
              <Wallet size={22} className="muted" />
              <span>{funds?.message ?? 'DhanHQ funds unavailable.'}</span>
            </div>
          ) : (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              <div className="kv-grid" style={{ gridTemplateColumns: '1fr 1fr' }}>
                <div className="kv-item">
                  <div className="kv-key">Available Balance</div>
                  <div className="kv-val pos">{formatInr(funds.availableBalance)}</div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">Utilized Margin</div>
                  <div className="kv-val warn">{formatInr(funds.utilizedMargin)}</div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">Collateral</div>
                  <div className="kv-val">{formatInr(funds.collateralAmount)}</div>
                </div>
                <div className="kv-item">
                  <div className="kv-key">Withdrawable</div>
                  <div className="kv-val info">{formatInr(funds.withdrawableBalance)}</div>
                </div>
              </div>
              <TimestampBadge utc={funds.capturedAtUtc} nowMs={nowMs} prefix="Captured" />
            </div>
          )}
        </div>
      </div>

      {/* Masked Runtime Configuration */}
      <div className="card">
        <div className="card-header">
          <div>
            <h2 className="card-title"><Settings2 size={14} className="info" /> Runtime Configuration (Read-Only, Secrets Masked)</h2>
            <div className="card-subtitle">Active non-sensitive settings loaded from appsettings & environment variables</div>
          </div>
          <TimestampBadge utc={config?.generatedAtUtc} nowMs={nowMs} prefix="Loaded" />
        </div>
        {config ? (
          <>
            {renderConfigSection('Trading & Schedule', config.trading)}
            {renderConfigSection('Risk & Sizing Guardrails', config.risk)}
            {renderConfigSection('V-Squeeze Strategy Parameters', config.strategy)}
            {renderConfigSection('DhanHQ Integration (Masked)', config.integrations.dhan)}
            {renderConfigSection('Telegram HITL (Masked)', config.integrations.telegram)}
            {renderConfigSection('AI Enrichment (Masked)', config.integrations.ai)}
            {renderConfigSection('Infrastructure & Dashboard', {
              ...config.integrations.infrastructure,
              ...Object.fromEntries(Object.entries(config.integrations.dashboard).map(([k, v]) => [`dashboard_${k}`, v])),
            })}
          </>
        ) : (
          <div className="empty-state">Loading runtime configuration…</div>
        )}
      </div>
    </div>
  );
};
