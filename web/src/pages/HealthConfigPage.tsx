import React, { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { CheckCircle2, HeartPulse, Layers, RefreshCw, ShieldAlert, Wallet, XCircle, AlertTriangle, MinusCircle } from 'lucide-react';
import { Bar, BarChart, Cell, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import type { ConfigResponse, FundsResponse, HealthResponse, SystemVersionResponse } from '../types';
import { api } from '../lib/api';
import { formatInr } from '../lib/format';
import { TimestampBadge } from '../components/Infographics';
import { RuntimeConfigEditor } from '../components/RuntimeConfigEditor';

interface ExecutionSettingsDto {
  executionMode: 'PAPER' | 'LIVE' | string;
  autoExecuteInPaperMode: boolean;
  autoExecuteInLiveMode: boolean;
  autoExecuteScannerSignals: boolean;
  notifyTelegramOnAllSignals: boolean;
  updatedAtUtc: string;
}

interface Props {
  health?: HealthResponse;
  funds?: FundsResponse;
  config?: ConfigResponse;
  versionInfo?: SystemVersionResponse;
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

export const HealthConfigPage: React.FC<Props> = ({
  health,
  funds,
  config,
  versionInfo,
  nowMs,
  busyAction,
  onRefreshHealth,
  onRefreshFunds,
}) => {
  const queryClient = useQueryClient();
  const [saving, setSaving] = useState(false);
  const [confirmLive, setConfirmLive] = useState('');
  const [settingsMsg, setSettingsMsg] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);

  const settingsQuery = useQuery({
    queryKey: ['execution-settings'],
    queryFn: () => api.get<ExecutionSettingsDto>('/api/v1/settings/execution'),
    refetchInterval: 15_000,
  });

  const es = settingsQuery.data;

  const updateSettings = async (patch: Record<string, unknown>) => {
    setSaving(true);
    setSettingsMsg(null);
    try {
      const updated = await api.put<ExecutionSettingsDto>('/api/v1/settings/execution', {
        ...patch,
        confirmLivePhrase: confirmLive.trim() || undefined,
      });
      queryClient.setQueryData(['execution-settings'], updated);
      queryClient.invalidateQueries({ queryKey: ['overview'] });
      queryClient.invalidateQueries({ queryKey: ['config'] });
      setConfirmLive('');
      setSettingsMsg({ kind: 'ok', text: `Saved: Mode=${updated.executionMode}, AutoPaper=${updated.autoExecuteInPaperMode}, AutoLive=${updated.autoExecuteInLiveMode}, AutoScanner=${updated.autoExecuteScannerSignals}` });
    } catch (err) {
      setSettingsMsg({ kind: 'err', text: err instanceof Error ? err.message : 'Failed updating execution settings' });
    } finally {
      setSaving(false);
    }
  };

  const deps = health?.dependencies ?? [];
  const latencyChart = deps
    .filter((d) => d.latencyMs !== null && d.latencyMs !== undefined)
    .map((d) => ({ name: d.name, latencyMs: d.latencyMs as number, status: d.status }));

  const healthyCount = deps.filter((d) => d.status === 'healthy').length;

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {/* Interactive Trade Execution Settings */}
      <div className="card">
        <div className="card-header" style={{ flexWrap: 'wrap' }}>
          <div>
            <h2 className="card-title">
              <ShieldAlert size={15} className={es?.executionMode === 'LIVE' ? 'neg' : 'info'} />
              Trade Execution Settings (Paper / Live Automation)
            </h2>
            <div className="card-subtitle">
              In <strong>PAPER</strong> mode, orders are <strong>NEVER sent to DhanHQ</strong> — profit/loss and all trade statistics are simulated & persisted in PostgreSQL.
            </div>
          </div>
          <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
            <span className={`badge ${es?.executionMode === 'LIVE' ? 'red' : 'blue'}`}>
              ACTIVE: {es?.executionMode ?? 'PAPER'}
            </span>
            <TimestampBadge utc={es?.updatedAtUtc} nowMs={nowMs} prefix="Updated" />
          </div>
        </div>

        <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))' }}>
          <div className="kv-item" style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
            <div className="kv-key">Execution Mode</div>
            <div className="segmented">
              <button
                className={`seg-btn ${es?.executionMode !== 'LIVE' ? 'active' : ''}`}
                disabled={saving}
                onClick={() => updateSettings({ executionMode: 'PAPER', autoExecuteInLiveMode: false })}
              >
                PAPER (Simulated)
              </button>
              <button
                className={`seg-btn ${es?.executionMode === 'LIVE' ? 'active' : ''}`}
                disabled={saving}
                onClick={() => updateSettings({ executionMode: 'LIVE' })}
              >
                LIVE (Broker)
              </button>
            </div>
          </div>

          <div className="kv-item" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10 }}>
            <div>
              <div className="kv-key">Auto-Execute in Paper</div>
              <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>Simulate trade & track P&L on every signal</div>
            </div>
            <button
              className={`btn btn-sm ${es?.autoExecuteInPaperMode ? 'btn-primary' : ''}`}
              disabled={saving || !es}
              onClick={() => updateSettings({ autoExecuteInPaperMode: !es?.autoExecuteInPaperMode })}
            >
              {es?.autoExecuteInPaperMode ? 'ON' : 'OFF'}
            </button>
          </div>

          <div className="kv-item" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10 }}>
            <div>
              <div className="kv-key">Auto-Execute in Live</div>
              <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>Auto-send broker order after risk gate</div>
            </div>
            <button
              className={`btn btn-sm ${es?.autoExecuteInLiveMode ? 'btn-danger' : ''}`}
              disabled={saving || !es}
              onClick={() => updateSettings({ autoExecuteInLiveMode: !es?.autoExecuteInLiveMode })}
            >
              {es?.autoExecuteInLiveMode ? 'ON' : 'OFF'}
            </button>
          </div>

          <div className="kv-item" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10 }}>
            <div>
              <div className="kv-key">Auto-Execute Scanner Signals</div>
              <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>Confirmed scanner Entry/SL/Target trades</div>
            </div>
            <button
              className={`btn btn-sm ${es?.autoExecuteScannerSignals ? 'btn-amber' : ''}`}
              disabled={saving || !es}
              onClick={() => updateSettings({ autoExecuteScannerSignals: !es?.autoExecuteScannerSignals })}
            >
              {es?.autoExecuteScannerSignals ? 'ON' : 'OFF'}
            </button>
          </div>

          <div className="kv-item" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10 }}>
            <div>
              <div className="kv-key">Telegram Signal Alerts</div>
              <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>Send Execute / SL / Target on signals</div>
            </div>
            <button
              className={`btn btn-sm ${es?.notifyTelegramOnAllSignals ? 'btn-primary' : ''}`}
              disabled={saving || !es}
              onClick={() => updateSettings({ notifyTelegramOnAllSignals: !es?.notifyTelegramOnAllSignals })}
            >
              {es?.notifyTelegramOnAllSignals ? 'ON' : 'OFF'}
            </button>
          </div>
        </div>

        <div style={{ display: 'flex', alignItems: 'center', gap: 10, marginTop: 12, flexWrap: 'wrap' }}>
          <input
            className="input mono"
            style={{ width: 240 }}
            placeholder="Type ENABLE LIVE to unlock live mode"
            value={confirmLive}
            onChange={(e) => setConfirmLive(e.target.value)}
          />
          <span style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>
            Required before switching to <strong>LIVE</strong> or turning on <strong>Auto-Execute in Live</strong>. Changes persist in Redis.
          </span>
        </div>

        {settingsMsg && (
          <div className={`banner ${settingsMsg.kind === 'ok' ? 'info' : 'danger'}`} style={{ marginTop: 10, padding: '8px 12px', fontSize: 12 }}>
            {settingsMsg.text}
          </div>
        )}
      </div>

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

      {/* Service Versions & Incremental Build */}
      <div className="card">
        <div className="card-header" style={{ flexWrap: 'wrap', gap: 10 }}>
          <div>
            <h2 className="card-title"><Layers size={15} className="info" /> Service Versions &amp; Incremental Build</h2>
            <div className="card-subtitle">
              Frontend <span className="mono">v{__APP_VERSION__}</span> · Backend{' '}
              <span className="mono">{versionInfo ? `v${versionInfo.version}` : 'loading…'}</span>
              {versionInfo ? ` · ${versionInfo.runtime} (${versionInfo.environment})` : ''}
            </div>
          </div>
          <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
            <span className="badge blue mono">UI Build #{__BUILD_NUMBER__}</span>
            {versionInfo && <span className="badge green mono">API Build #{versionInfo.buildNumber}</span>}
          </div>
        </div>
        <div style={{ overflowX: 'auto' }}>
          <table>
            <thead>
              <tr>
                <th>Service / Module</th>
                <th>Role</th>
                <th>Version</th>
                <th>Build #</th>
                <th>Assembly / Artifact</th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <td className="mono" style={{ fontWeight: 600 }}>AgentMark.Dashboard</td>
                <td>Frontend React + Vite UI</td>
                <td className="mono">v{__APP_VERSION__}</td>
                <td><span className="badge blue mono">#{__BUILD_NUMBER__}</span></td>
                <td className="mono" style={{ fontSize: 11, color: 'var(--text-secondary)' }}>Built {__BUILD_TIME_UTC__}</td>
              </tr>
              {(versionInfo?.services ?? []).map((svc) => (
                <tr key={svc.name}>
                  <td className="mono" style={{ fontWeight: 600 }}>{svc.name}</td>
                  <td>{svc.role}</td>
                  <td className="mono">v{svc.version}</td>
                  <td><span className="badge green mono">#{svc.buildNumber}</span></td>
                  <td className="mono" style={{ fontSize: 11, color: 'var(--text-secondary)' }}>{svc.assemblyVersion}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {/* Editable Runtime Configuration (Only Secrets Masked) */}
      <RuntimeConfigEditor config={config} nowMs={nowMs} />
    </div>
  );
};
