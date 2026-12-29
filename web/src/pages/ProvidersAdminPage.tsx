import React from 'react';
import { Database, RefreshCw, Server, Settings2 } from 'lucide-react';
import type { ProviderRegistryEntry, ScannerSummaryItem } from '../typesUniversal';
import { TimestampBadge } from '../components/Infographics';

interface Props {
  providers: ProviderRegistryEntry[];
  scanners: ScannerSummaryItem[];
  nowMs: number;
  busyAction: string | null;
  onRefreshAllProviders: () => void;
  onTestProvider: (providerId: string) => void;
  onToggleScanner: (scannerId: string, enabled: boolean) => void;
  generatedAtUtc?: string;
}

const healthBadge = (status: string) =>
  status === 'HEALTHY' ? 'green'
    : status === 'DEGRADED' || status === 'UNCONFIGURED' ? 'amber'
    : status === 'UNHEALTHY' ? 'red' : '';

export const ProvidersAdminPage: React.FC<Props> = ({
  providers,
  scanners,
  nowMs,
  busyAction,
  onRefreshAllProviders,
  onTestProvider,
  onToggleScanner,
  generatedAtUtc,
}) => (
  <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
    <div className="card">
      <div className="card-header" style={{ flexWrap: 'wrap' }}>
        <div>
          <h2 className="card-title"><Database size={15} className="info" /> Market-Data & Intelligence Provider Registry</h2>
          <div className="card-subtitle">Automated providers only (no manual uploads). Secret references only — API keys stay strictly server-side.</div>
        </div>
        <div style={{ display: 'flex', gap: 10, alignItems: 'center' }}>
          <TimestampBadge utc={generatedAtUtc} nowMs={nowMs} />
          <button className="btn btn-sm btn-primary" disabled={busyAction !== null} onClick={onRefreshAllProviders}>
            <RefreshCw size={12} /> Test All Providers
          </button>
        </div>
      </div>

      <div className="grid-kpi" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(300px, 1fr))' }}>
        {providers.map((p) => (
          <div key={p.providerId} style={{ padding: 14, borderRadius: 10, background: 'var(--bg-subtle)', border: '1px solid var(--border-subtle)', display: 'flex', flexDirection: 'column', gap: 8 }}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', gap: 8 }}>
              <div>
                <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                  <Server size={13} className="info" />
                  <strong style={{ fontSize: 13.5 }}>{p.providerName}</strong>
                </div>
                <div className="mono muted" style={{ fontSize: 10.5 }}>{p.providerId} · {p.providerType} · Priority {p.priority}</div>
              </div>
              <span className={`badge ${healthBadge(p.healthStatus)}`}>{p.healthStatus}</span>
            </div>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 4 }}>
              {p.supportedDatasets.map((ds) => <span key={ds} className="badge">{ds}</span>)}
            </div>
            <div className="mono muted" style={{ fontSize: 10.5 }}>Secret Ref: {p.secretReference}</div>
            {p.lastError && <div style={{ fontSize: 11.5, color: 'var(--amber)' }}>{p.lastError}</div>}
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginTop: 'auto', paddingTop: 6, borderTop: '1px solid var(--border-subtle)' }}>
              <TimestampBadge utc={p.lastCheckedUtc} nowMs={nowMs} prefix="Checked" />
              <button className="btn btn-sm" disabled={busyAction !== null} onClick={() => onTestProvider(p.providerId)}>Test</button>
            </div>
          </div>
        ))}
      </div>
    </div>

    <div className="card">
      <div className="card-header">
        <div>
          <h2 className="card-title"><Settings2 size={14} className="info" /> Scanner Configuration Matrix</h2>
          <div className="card-subtitle">Enable/disable individual scanners cleanly without affecting existing TradingAgent strategies</div>
        </div>
      </div>
      <div className="table-wrap">
        <table className="data-table">
          <thead>
            <tr><th>ID</th><th>Name</th><th>Category</th><th>Rule Version</th><th>Schedule</th><th>Mode</th><th className="center">Scheduled</th></tr>
          </thead>
          <tbody>
            {scanners.map((s) => (
              <tr key={s.scannerId}>
                <td className="mono" style={{ color: 'var(--text-primary)' }}>{s.scannerId}</td>
                <td>{s.displayName}</td>
                <td><span className="badge blue">{s.category}</span></td>
                <td className="mono">v{s.ruleVersion}</td>
                <td>{s.scheduleDescription}</td>
                <td><span className="badge">READ-ONLY</span></td>
                <td className="center">
                  <button className={`btn btn-sm ${s.enabled ? 'btn-primary' : ''}`} onClick={() => onToggleScanner(s.scannerId, !s.enabled)}>
                    {s.enabled ? 'Enabled' : 'Disabled'}
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  </div>
);
