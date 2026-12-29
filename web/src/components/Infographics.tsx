import React from 'react';
import { Clock } from 'lucide-react';
import { formatIstTime, formatRelativeAge, formatUtcIsoShort } from '../lib/format';

export const TimestampBadge: React.FC<{
  utc: string | null | undefined;
  nowMs: number;
  prefix?: string;
  staleAfterSec?: number;
}> = ({ utc, nowMs, prefix = 'Updated', staleAfterSec }) => {
  const ageSec = utc ? Math.max(0, (nowMs - new Date(utc).getTime()) / 1000) : Infinity;
  const isStale = staleAfterSec !== undefined && ageSec > staleAfterSec;
  return (
    <span
      className={`stamp ${isStale ? 'stale' : ''}`}
      title={formatUtcIsoShort(utc)}
    >
      <Clock size={11} />
      {prefix}: {utc ? `${formatIstTime(utc)} (${formatRelativeAge(utc, nowMs)})` : 'waiting…'}
    </span>
  );
};

export const RadialGauge: React.FC<{
  value: number;
  max: number;
  size?: number;
  strokeWidth?: number;
  color: string;
  trackColor?: string;
  centerLabel: string;
  subLabel?: string;
}> = ({
  value,
  max,
  size = 112,
  strokeWidth = 9,
  color,
  trackColor = 'hsl(222, 20%, 15%)',
  centerLabel,
  subLabel,
}) => {
  const r = (size - strokeWidth) / 2;
  const circumference = 2 * Math.PI * r;
  const ratio = max > 0 ? Math.max(0, Math.min(1, value / max)) : 0;
  const dashOffset = circumference * (1 - ratio);

  return (
    <div style={{ position: 'relative', width: size, height: size, flexShrink: 0 }}>
      <svg width={size} height={size} style={{ transform: 'rotate(-90deg)' }}>
        <circle
          cx={size / 2}
          cy={size / 2}
          r={r}
          fill="none"
          stroke={trackColor}
          strokeWidth={strokeWidth}
        />
        <circle
          cx={size / 2}
          cy={size / 2}
          r={r}
          fill="none"
          stroke={color}
          strokeWidth={strokeWidth}
          strokeLinecap="round"
          strokeDasharray={circumference}
          strokeDashoffset={dashOffset}
          style={{ transition: 'stroke-dashoffset 0.45s ease, stroke 0.3s ease' }}
        />
      </svg>
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
          textAlign: 'center',
        }}
      >
        <span className="mono" style={{ fontSize: size >= 100 ? 18 : 13, fontWeight: 700, lineHeight: 1.1 }}>
          {centerLabel}
        </span>
        {subLabel && (
          <span style={{ fontSize: 10, color: 'var(--text-muted)', marginTop: 2 }}>
            {subLabel}
          </span>
        )}
      </div>
    </div>
  );
};

export const VixRegimeMeter: React.FC<{
  vix: number;
  lowThreshold: number;
  highThreshold: number;
  slope5Day: number;
  regimeLabel: string;
}> = ({ vix, lowThreshold, highThreshold, slope5Day, regimeLabel }) => {
  const min = 8;
  const max = 32;
  const clamped = Math.max(min, Math.min(max, vix || min));
  const pct = ((clamped - min) / (max - min)) * 100;
  const slopeColor = slope5Day > 0 ? 'var(--amber)' : slope5Day < 0 ? 'var(--green)' : 'var(--text-muted)';

  return (
    <div>
      <div style={{ display: 'flex', alignItems: 'baseline', justifyContent: 'space-between', gap: 10 }}>
        <div style={{ display: 'flex', alignItems: 'baseline', gap: 8 }}>
          <span className="mono" style={{ fontSize: 26, fontWeight: 700 }}>
            {vix > 0 ? vix.toFixed(2) : '—'}
          </span>
          <span className={`badge ${vix >= highThreshold ? 'red' : vix <= lowThreshold ? 'blue' : 'green'}`}>
            {regimeLabel || 'Unknown'}
          </span>
        </div>
        <span className="mono" style={{ fontSize: 12, color: slopeColor }}>
          5D slope: {slope5Day >= 0 ? '+' : ''}{slope5Day.toFixed(2)} {slope5Day > 0 ? '↑' : slope5Day < 0 ? '↓' : '→'}
        </span>
      </div>
      <div className="vix-scale">
        {vix > 0 && <div className="vix-marker" style={{ left: `${pct}%` }} title={`VIX ${vix.toFixed(2)}`} />}
      </div>
      <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10.5, color: 'var(--text-muted)' }}>
        <span>Low (&lt; {lowThreshold})</span>
        <span>Normal ({lowThreshold}–{highThreshold})</span>
        <span>High (&gt; {highThreshold})</span>
      </div>
    </div>
  );
};

export const MarketSessionTimeline: React.FC<{
  istMinutesOfDay: number;
  sessionState: string;
}> = ({ istMinutesOfDay, sessionState }) => {
  // Display window: 08:15 (495m) -> 15:45 (945m) = 450 minutes
  const start = 8 * 60 + 15;
  const end = 15 * 60 + 45;
  const span = end - start;
  const toPct = (h: number, m: number) => Math.max(0, Math.min(100, ((h * 60 + m - start) / span) * 100));
  const nowPct = ((istMinutesOfDay - start) / span) * 100;
  const showNow = istMinutesOfDay >= start && istMinutesOfDay <= end;

  return (
    <div>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
        <span style={{ fontSize: 11.5, color: 'var(--text-secondary)' }}>
          Trading Session Schedule (IST)
        </span>
        <span className={`badge ${sessionState === 'Entry Window Active' ? 'green' : sessionState.includes('Closed') ? '' : 'blue'}`}>
          {sessionState}
        </span>
      </div>
      <div className="timeline-track">
        {/* Pre-market sync & check 08:30 - 09:15 */}
        <div
          className="timeline-seg"
          style={{
            left: `${toPct(8, 30)}%`,
            width: `${toPct(9, 15) - toPct(8, 30)}%`,
            background: 'hsla(199, 89%, 56%, 0.22)',
            color: '#bae6fd',
          }}
          title="08:30 Scrip Sync · 08:40 Token Check"
        >
          Sync
        </div>
        {/* Morning Entry Window 09:30 - 11:15 */}
        <div
          className="timeline-seg"
          style={{
            left: `${toPct(9, 30)}%`,
            width: `${toPct(11, 15) - toPct(9, 30)}%`,
            background: 'hsla(156, 72%, 44%, 0.28)',
            color: '#a7f3d0',
          }}
          title="09:30–11:15 Morning V-Squeeze Entry Window"
        >
          Morning Entry
        </div>
        {/* Midday Monitor 11:15 - 13:30 */}
        <div
          className="timeline-seg"
          style={{
            left: `${toPct(11, 15)}%`,
            width: `${toPct(13, 30) - toPct(11, 15)}%`,
            background: 'hsla(215, 16%, 45%, 0.16)',
            color: 'var(--text-muted)',
          }}
          title="11:15–13:30 Midday Chop Filter (Monitoring Only)"
        >
          Chop Filter
        </div>
        {/* Afternoon Entry Window 13:30 - 14:45 */}
        <div
          className="timeline-seg"
          style={{
            left: `${toPct(13, 30)}%`,
            width: `${toPct(14, 45) - toPct(13, 30)}%`,
            background: 'hsla(156, 72%, 44%, 0.28)',
            color: '#a7f3d0',
          }}
          title="13:30–14:45 Afternoon Entry Window"
        >
          Afternoon
        </div>
        {/* Hard Square-Off 15:15 - 15:30 */}
        <div
          className="timeline-seg"
          style={{
            left: `${toPct(15, 15)}%`,
            width: `${toPct(15, 30) - toPct(15, 15)}%`,
            background: 'hsla(0, 78%, 58%, 0.38)',
            color: '#fecaca',
          }}
          title="15:15 Hard Intraday Square-Off"
        >
          EOD
        </div>
        {showNow && (
          <div className="timeline-now" style={{ left: `${nowPct}%` }} title="Current IST time" />
        )}
      </div>
      <div className="timeline-ticks">
        <span>08:15</span>
        <span>09:30</span>
        <span>11:15</span>
        <span>13:30</span>
        <span>14:45</span>
        <span>15:15</span>
        <span>15:45</span>
      </div>
    </div>
  );
};

export const PriceRangeLadder: React.FC<{
  sl: number;
  entry: number;
  target: number;
  current?: number;
}> = ({ sl, entry, target, current }) => {
  const min = Math.min(sl, entry, target, current ?? entry) * 0.96;
  const max = Math.max(sl, entry, target, current ?? entry) * 1.04;
  const span = Math.max(0.01, max - min);
  const pos = (v: number) => `${Math.max(2, Math.min(98, ((v - min) / span) * 100))}%`;

  return (
    <div>
      <div className="price-ladder">
        <div className="ladder-pin" style={{ left: pos(sl), background: 'var(--red)' }} title={`Hard SL ₹${sl.toFixed(2)}`} />
        <div className="ladder-pin" style={{ left: pos(entry), background: 'var(--blue)' }} title={`Entry ₹${entry.toFixed(2)}`} />
        <div className="ladder-pin" style={{ left: pos(target), background: 'var(--green)' }} title={`Target 1 ₹${target.toFixed(2)}`} />
        {current !== undefined && (
          <div
            className="ladder-pin"
            style={{ left: pos(current), background: '#fff', width: 5, height: 22, top: -6 }}
            title={`Current LTP ₹${current.toFixed(2)}`}
          />
        )}
      </div>
      <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10.5 }} className="mono">
        <span className="neg">SL ₹{sl.toFixed(2)}</span>
        <span className="info">Entry ₹{entry.toFixed(2)}</span>
        {current !== undefined && <span style={{ color: '#fff' }}>LTP ₹{current.toFixed(2)}</span>}
        <span className="pos">T1 ₹{target.toFixed(2)}</span>
      </div>
    </div>
  );
};
