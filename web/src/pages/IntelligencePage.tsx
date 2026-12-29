import React, { useState } from 'react';
import { Globe, Newspaper, RefreshCw, ShieldAlert } from 'lucide-react';
import { Bar, BarChart, Cell, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import {
  SEVERITY_NAMES,
  VERIFICATION_NAMES,
  enumLabel,
  type MacroSnapshot,
  type NewsItem,
} from '../typesUniversal';
import { formatIstDateTime } from '../lib/format';
import { RadialGauge, TimestampBadge } from '../components/Infographics';
import { ExpandableCard } from '../components/ExpandableCard';

interface Props {
  news: NewsItem[];
  sentiment?: { overallSentiment: number; totalEvents: number; byGeography: Array<{ geography: string; count: number; avgSentiment: number }>; generatedAtUtc: string };
  sectorImpact?: Array<{ sector: string; eventCount: number; avgSentiment: number; highSeverityCount: number }>;
  macro?: { available: boolean; snapshot: MacroSnapshot | null; generatedAtUtc: string };
  fiiDii?: { available: boolean; note?: string | null; items: Array<{ sessionDateIst: string; fiiNetCr: number | null; diiNetCr: number | null }>; generatedAtUtc: string };
  nowMs: number;
  busyAction: string | null;
  onRefreshNews: () => void;
  onRefreshMacro: () => void;
}

export const IntelligencePage: React.FC<Props> = ({
  news,
  sentiment,
  sectorImpact,
  macro,
  fiiDii,
  nowMs,
  busyAction,
  onRefreshNews,
  onRefreshMacro,
}) => {
  const [geoFilter, setGeoFilter] = useState('All');
  const geos = ['All', ...Array.from(new Set(news.map((n) => n.geography)))];
  const filtered = geoFilter === 'All' ? news : news.filter((n) => n.geography === geoFilter);
  const overall = sentiment?.overallSentiment ?? 50;

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {/* Controls & Sentiment Overview */}
      <div className="grid-12">
        <div className="card span-4" style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', justifyContent: 'center', gap: 10 }}>
          <h2 className="card-title"><Globe size={14} className="info" /> Aggregate News Sentiment</h2>
          <RadialGauge
            value={overall}
            max={100}
            size={122}
            strokeWidth={10}
            color={overall >= 58 ? 'var(--green)' : overall <= 42 ? 'var(--red)' : 'var(--amber)'}
            centerLabel={`${overall.toFixed(0)}`}
            subLabel="0–100 Scale"
          />
          <div style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>{sentiment?.totalEvents ?? 0} automated events ingested</div>
          <button className="btn btn-sm btn-primary" disabled={busyAction !== null} onClick={onRefreshNews}>
            <RefreshCw size={12} /> {busyAction === 'news' ? 'Polling RSS/API…' : 'Poll News Feeds Now'}
          </button>
        </div>

        <div className="card span-8">
          <div className="card-header">
            <div>
              <h2 className="card-title">Sector Impact Heatmap (from Official RSS & News)</h2>
              <div className="card-subtitle">Average 0–100 sentiment score per NSE sector</div>
            </div>
            <TimestampBadge utc={sentiment?.generatedAtUtc} nowMs={nowMs} />
          </div>
          {!sectorImpact?.length ? (
            <div className="empty-state">No sector-tagged news events yet. Click "Poll News Feeds Now" to pull RBI/SEBI official RSS.</div>
          ) : (
            <div style={{ width: '100%', height: 220 }}>
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={sectorImpact}>
                  <XAxis dataKey="sector" stroke="#64748b" fontSize={10.5} />
                  <YAxis domain={[0, 100]} stroke="#64748b" fontSize={11} />
                  <Tooltip contentStyle={{ background: '#111827', border: '1px solid #334155', borderRadius: 8, fontSize: 12 }} />
                  <Bar dataKey="avgSentiment" name="Avg Sentiment" radius={[5, 5, 0, 0]}>
                    {sectorImpact.map((s) => (
                      <Cell key={s.sector} fill={s.avgSentiment >= 58 ? '#10b981' : s.avgSentiment <= 42 ? '#ef4444' : '#f59e0b'} />
                    ))}
                  </Bar>
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>
      </div>

      {/* Macro & FII/DII */}
      <div className="grid-2">
        <div className="card">
          <div className="card-header">
            <div>
              <h2 className="card-title">Global Macro & FX Snapshot</h2>
              <div className="card-subtitle">{macro?.snapshot ? `Source: ${macro.snapshot.provider}` : 'Automated ECB daily XML + optional FRED API'}</div>
            </div>
            <button className="btn btn-sm" disabled={busyAction !== null} onClick={onRefreshMacro}>
              <RefreshCw size={12} /> Refresh
            </button>
          </div>
          {!macro?.snapshot ? (
            <div className="empty-state">No macro snapshot fetched yet.</div>
          ) : (
            <div className="kv-grid">
              <div className="kv-item"><div className="kv-key">USD / INR</div><div className="kv-val info">{macro.snapshot.usdInr !== null ? `₹${macro.snapshot.usdInr.toFixed(4)}` : 'Missing'}</div></div>
              <div className="kv-item"><div className="kv-key">Brent Crude</div><div className="kv-val">{macro.snapshot.brentCrude !== null ? `$${macro.snapshot.brentCrude.toFixed(2)}` : 'Needs FRED key'}</div></div>
              <div className="kv-item"><div className="kv-key">WTI Crude</div><div className="kv-val">{macro.snapshot.wtiCrude !== null ? `$${macro.snapshot.wtiCrude.toFixed(2)}` : 'Needs FRED key'}</div></div>
              <div className="kv-item"><div className="kv-key">US 10Y Yield</div><div className="kv-val">{macro.snapshot.us10YearYield !== null ? `${macro.snapshot.us10YearYield.toFixed(2)}%` : 'Needs FRED key'}</div></div>
            </div>
          )}
        </div>

        <div className="card">
          <div className="card-header">
            <div>
              <h2 className="card-title">FII / DII Institutional Flows</h2>
              <div className="card-subtitle">Automated institutional flow feed</div>
            </div>
            <TimestampBadge utc={fiiDii?.generatedAtUtc} nowMs={nowMs} />
          </div>
          {!fiiDii?.available ? (
            <div className="empty-state">
              <ShieldAlert size={20} className="muted" />
              <span>{fiiDii?.note ?? 'FII/DII provider not configured (missing data stays empty — never estimated).'}</span>
            </div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead><tr><th>Session</th><th className="num">FII Net (Cr)</th><th className="num">DII Net (Cr)</th></tr></thead>
                <tbody>
                  {fiiDii.items.map((x) => (
                    <tr key={x.sessionDateIst}>
                      <td className="mono">{x.sessionDateIst}</td>
                      <td className={`num mono ${(x.fiiNetCr ?? 0) >= 0 ? 'pos' : 'neg'}`}>{x.fiiNetCr ?? '—'}</td>
                      <td className={`num mono ${(x.diiNetCr ?? 0) >= 0 ? 'pos' : 'neg'}`}>{x.diiNetCr ?? '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      </div>

      {/* News Feed */}
      <ExpandableCard
        title={<><Newspaper size={14} className="info" /> Automated News & Geopolitical Events ({filtered.length})</>}
        subtitle="Headlines, official links & short permitted excerpts only — never fabricates rumours as facts"
        actions={
          <div className="segmented" style={{ flexWrap: 'wrap' }}>
            {geos.map((g) => (
              <button key={g} className={`seg-btn ${geoFilter === g ? 'active' : ''}`} onClick={() => setGeoFilter(g)}>{g}</button>
            ))}
          </div>
        }
      >
        {() =>
          filtered.length === 0 ? (
            <div className="empty-state">No events match the filter. Official RBI/SEBI RSS polling runs automatically every 10 minutes.</div>
          ) : (
            <div className="table-wrap">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Headline & Source</th>
                    <th>Geo / Category</th>
                    <th>Severity</th>
                    <th>Verification</th>
                    <th>Impact</th>
                    <th className="num">Sentiment</th>
                    <th>Sectors</th>
                    <th>Published (IST)</th>
                  </tr>
                </thead>
                <tbody>
                  {filtered.map((n) => (
                    <tr key={n.eventId}>
                      <td style={{ maxWidth: 360 }}>
                        {n.url ? (
                          <a href={n.url} target="_blank" rel="noreferrer" style={{ color: 'var(--text-primary)', textDecoration: 'none', fontWeight: 500 }}>
                            {n.headline}
                          </a>
                        ) : (
                          <span style={{ color: 'var(--text-primary)', fontWeight: 500 }}>{n.headline}</span>
                        )}
                        <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>{n.source} · Credibility {n.credibilityScore}%</div>
                      </td>
                      <td>{n.geography}<div className="muted" style={{ fontSize: 11 }}>{n.category}</div></td>
                      <td><span className={`badge ${enumLabel(n.severity, SEVERITY_NAMES) === 'Critical' || enumLabel(n.severity, SEVERITY_NAMES) === 'High' ? 'red' : 'amber'}`}>{enumLabel(n.severity, SEVERITY_NAMES)}</span></td>
                      <td><span className="badge blue">{enumLabel(n.verificationStatus, VERIFICATION_NAMES)}</span></td>
                      <td><span className={`badge ${n.impactColor === 'GREEN' ? 'green' : n.impactColor === 'RED' ? 'red' : 'amber'}`}>{n.impactColor ?? 'AMBER'}</span></td>
                      <td className={`num mono ${n.sentimentScore >= 58 ? 'pos' : n.sentimentScore <= 42 ? 'neg' : 'warn'}`}>{n.sentimentScore.toFixed(0)}</td>
                      <td style={{ fontSize: 11 }}>{n.affectedSectors.join(', ') || 'Broad'}</td>
                      <td className="mono" style={{ fontSize: 11 }}>{formatIstDateTime(n.publishedAtUtc)}</td>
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
