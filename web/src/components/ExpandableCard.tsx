import React, { useEffect, useState } from 'react';
import { Maximize2, Minimize2 } from 'lucide-react';

interface ExpandableCardProps {
  title: React.ReactNode;
  subtitle?: React.ReactNode;
  actions?: React.ReactNode;
  children: (isFullscreen: boolean) => React.ReactNode;
  className?: string;
  style?: React.CSSProperties;
}

/**
 * Institutional card wrapper with a crisp Fullscreen (Maximize / Minimize) toggle
 * and Escape-key dismissal so dense tables like Option Chain, Signals, and Logs
 * can be inspected distraction-free.
 */
export const ExpandableCard: React.FC<ExpandableCardProps> = ({
  title,
  subtitle,
  actions,
  children,
  className = '',
  style,
}) => {
  const [fullscreen, setFullscreen] = useState(false);

  useEffect(() => {
    if (!fullscreen) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setFullscreen(false);
    };
    const prevOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    window.addEventListener('keydown', onKeyDown);
    return () => {
      document.body.style.overflow = prevOverflow;
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [fullscreen]);

  return (
    <div className={`card ${fullscreen ? 'card-fullscreen' : ''} ${className}`} style={style}>
      <div className="card-header" style={{ flexWrap: 'wrap' }}>
        <div>
          <h2 className="card-title">{title}</h2>
          {subtitle && <div className="card-subtitle">{subtitle}</div>}
        </div>
        <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
          {actions}
          <button
            type="button"
            className="btn btn-sm fullscreen-btn"
            onClick={() => setFullscreen((v) => !v)}
            title={fullscreen ? 'Exit full screen (Esc)' : 'Expand to full screen'}
            aria-label={fullscreen ? 'Exit full screen' : 'Expand to full screen'}
          >
            {fullscreen ? <Minimize2 size={13} /> : <Maximize2 size={13} />}
            <span>{fullscreen ? 'Exit' : 'Full Screen'}</span>
          </button>
        </div>
      </div>
      <div className={fullscreen ? 'card-fullscreen-body' : ''}>
        {children(fullscreen)}
      </div>
    </div>
  );
};
