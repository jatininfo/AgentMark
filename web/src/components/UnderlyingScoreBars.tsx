import React from 'react';
import type { UnderlyingScoreBreakdown } from '../typesUniversal';

interface Props {
  score?: UnderlyingScoreBreakdown;
  compact?: boolean;
}

const barColor = (val: number, hasData: boolean) => {
  if (!hasData) return '#475569';
  if (val >= 65) return '#10b981';
  if (val >= 45) return '#f59e0b';
  return '#ef4444';
};

export const UnderlyingScoreBars: React.FC<Props> = ({ score, compact = false }) => {
  if (!score) {
    return null;
  }

  const pillars = [
    { key: 'F', label: 'Fundamental', val: score.fundamentalScore, hasData: score.hasFundamentals, summary: score.fundamentalSummary },
    { key: 'T', label: 'Technical', val: score.technicalScore, hasData: score.hasTechnicals, summary: score.technicalSummary },
    { key: 'S', label: 'Sentimental', val: score.sentimentalScore, hasData: score.hasSentiment, summary: score.sentimentalSummary },
  ];

  const tooltip = [
    `${score.symbol} · ${score.assetClass ?? 'Equity'} (${score.weights ?? 'T:35% / F:45% / S:20%'}) — Composite ${score.compositeScore.toFixed(0)}/100`,
    ...pillars.map((p) => `${p.label}: ${p.hasData ? `${p.val.toFixed(0)}/100` : 'N/A'} — ${p.summary}`),
  ].join('\n');

  if (compact) {
    return (
      <div
        title={tooltip}
        style={{
          display: 'inline-flex',
          alignItems: 'center',
          gap: 6,
          padding: '2px 6px',
          borderRadius: 5,
          background: 'rgba(15, 23, 42, 0.55)',
          border: '1px solid rgba(148, 163, 184, 0.16)',
        }}
      >
        {pillars.map((p) => {
          const pct = Math.max(0, Math.min(100, p.val));
          const color = barColor(p.val, p.hasData);
          return (
            <div key={p.key} style={{ display: 'flex', alignItems: 'center', gap: 3 }}>
              <span style={{ fontSize: 9.5, fontWeight: 700, color: 'var(--text-muted)' }}>{p.key}</span>
              <div style={{ width: 22, height: 5, borderRadius: 3, background: 'rgba(148, 163, 184, 0.18)', overflow: 'hidden' }}>
                <div style={{ width: `${pct}%`, height: '100%', background: color, borderRadius: 3 }} />
              </div>
              <span className="mono" style={{ fontSize: 9.5, color: p.hasData ? 'var(--text-primary)' : 'var(--text-dim)' }}>
                {p.hasData ? Math.round(p.val) : '—'}
              </span>
            </div>
          );
        })}
      </div>
    );
  }

  return (
    <div
      title={tooltip}
      style={{
        display: 'flex',
        flexDirection: 'column',
        gap: 4,
        padding: '6px 8px',
        borderRadius: 7,
        background: 'rgba(15, 23, 42, 0.45)',
        border: '1px solid var(--border-subtle)',
        minWidth: 185,
      }}
    >
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', fontSize: 9.5, color: 'var(--text-muted)', marginBottom: 1 }}>
        <span>{score.assetClass ?? 'SwingStock'}</span>
        <span className="mono" style={{ color: 'var(--text-primary)', fontWeight: 700 }}>Score {Math.round(score.compositeScore)}/100</span>
      </div>
      {pillars.map((p) => {
        const pct = Math.max(0, Math.min(100, p.val));
        const color = barColor(p.val, p.hasData);
        return (
          <div key={p.key} style={{ display: 'grid', gridTemplateColumns: '76px 1fr 28px', alignItems: 'center', gap: 6 }}>
            <span style={{ fontSize: 10, color: 'var(--text-secondary)', fontWeight: 600 }}>{p.label}</span>
            <div style={{ height: 6, borderRadius: 3, background: 'rgba(148, 163, 184, 0.16)', overflow: 'hidden' }}>
              <div style={{ width: `${pct}%`, height: '100%', background: color, borderRadius: 3, transition: 'width 0.3s ease' }} />
            </div>
            <span className="mono" style={{ fontSize: 10.5, textAlign: 'right', color: p.hasData ? color : 'var(--text-dim)', fontWeight: 700 }}>
              {p.hasData ? Math.round(p.val) : 'N/A'}
            </span>
          </div>
        );
      })}
    </div>
  );
};
