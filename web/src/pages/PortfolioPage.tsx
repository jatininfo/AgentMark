import React, { useState } from 'react';
import type { OrderAuditItem, Portfolio, PortfolioLedgerEntry, PortfolioPositionItem, PortfolioSummary } from '../types';
import { formatInr, formatIstDateTime } from '../lib/format';

interface Props {
  portfolios: Portfolio[];
  selectedId: string | null;
  summary?: PortfolioSummary;
  ledger: PortfolioLedgerEntry[];
  positions: PortfolioPositionItem[];
  orders: OrderAuditItem[];
  busyAction: string | null;
  onSelect: (id: string) => void;
  onCreate: (name: string, type: string) => void;
  onCashMovement: (kind: 'deposit' | 'withdraw', amount: number, notes: string) => void;
  onRiskLimit: (amount: number) => void;
}

const enumText = (value: string | number, map?: Record<number, string>) =>
  typeof value === 'number' ? (map?.[value] ?? String(value)) : value;
const TYPE_LABELS: Record<number, string> = { 0: 'Virtual', 1: 'Real' };
const LEDGER_LABELS: Record<number, string> = { 0: 'Deposit', 1: 'Withdrawal', 2: 'RealizedPnl', 3: 'FeeAdjustment' };

export const PortfolioPage: React.FC<Props> = ({
  portfolios, selectedId, summary, ledger, positions, orders, busyAction, onSelect, onCreate, onCashMovement, onRiskLimit,
}) => {
  const [newName, setNewName] = useState('');
  const [newType, setNewType] = useState('Virtual');
  const [amount, setAmount] = useState('');
  const [notes, setNotes] = useState('');
  const [riskLimit, setRiskLimit] = useState('');

  const submitCreate = (event: React.FormEvent) => {
    event.preventDefault();
    if (newName.trim()) onCreate(newName.trim(), newType);
  };
  const submitCash = (kind: 'deposit' | 'withdraw') => {
    const value = Number(amount);
    if (value > 0) onCashMovement(kind, value, notes.trim());
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      <div className="card">
        <div className="card-header"><div><h2 className="card-title">Portfolio Management</h2><div className="card-subtitle">Separate virtual and real trading capital with auditable cash movements.</div></div></div>
        <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap', alignItems: 'end' }}>
          <label style={{ flex: '1 1 260px' }}>Active portfolio<select className="input" value={selectedId ?? ''} onChange={e => onSelect(e.target.value)} disabled={!portfolios.length || busyAction !== null}>
            {portfolios.map(p => <option key={p.portfolioId} value={p.portfolioId}>{p.name} · {enumText(p.type, TYPE_LABELS)}</option>)}
          </select></label>
          <form onSubmit={submitCreate} style={{ display: 'flex', gap: 8, flex: '2 1 420px', flexWrap: 'wrap' }}>
            <input className="input" placeholder="New portfolio name" value={newName} onChange={e => setNewName(e.target.value)} />
            <select className="input" value={newType} onChange={e => setNewType(e.target.value)}><option value="Virtual">Virtual</option><option value="Real">Real</option></select>
            <button className="btn btn-primary btn-sm" disabled={busyAction !== null || !newName.trim()}>Create</button>
          </form>
        </div>
      </div>

      {summary ? <>
        <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(165px, 1fr))', gap: 12 }}>
          {[
            ['Equity', summary.equityInr], ['Cash', summary.cashBalanceInr], ['Buying Power', summary.availableBuyingPowerInr],
            ['Exposure', summary.openExposureInr], ['Total P&L', summary.totalPnlInr], ['Risk Cap', summary.portfolioRiskCapInr],
          ].map(([label, value]) => <div className="card" key={String(label)}><div className="card-subtitle">{label}</div><div className={`mono ${(Number(value) >= 0 || label === 'Risk Cap') ? 'pos' : 'neg'}`} style={{ fontSize: 19, fontWeight: 700 }}>{formatInr(Number(value), label === 'Total P&L')}</div></div>)}
        </div>
        <div className="card">
          <div className="card-header"><div><h2 className="card-title">{summary.name}</h2><div className="card-subtitle"><span className="badge blue">{enumText(summary.type, TYPE_LABELS)}</span> Realized {formatInr(summary.realizedPnlInr, true)} · Unrealized {formatInr(summary.unrealizedPnlInr, true)}</div></div></div>
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'end' }}>
            <input className="input" type="number" min="0.01" step="0.01" placeholder="Amount INR" value={amount} onChange={e => setAmount(e.target.value)} />
            <input className="input" placeholder="Notes (optional)" value={notes} onChange={e => setNotes(e.target.value)} />
            <button className="btn btn-primary btn-sm" disabled={busyAction !== null || !(Number(amount) > 0)} onClick={() => submitCash('deposit')}>Deposit</button>
            <button className="btn btn-amber btn-sm" disabled={busyAction !== null || !(Number(amount) > 0)} onClick={() => submitCash('withdraw')}>Withdraw</button>
            <input className="input" type="number" min="0" step="0.01" placeholder="Max risk cap" value={riskLimit} onChange={e => setRiskLimit(e.target.value)} />
            <button className="btn btn-sm" disabled={busyAction !== null || !(Number(riskLimit) >= 0)} onClick={() => onRiskLimit(Number(riskLimit))}>Set Risk Cap</button>
          </div>
        </div>
        <div className="card"><div className="card-header"><h2 className="card-title">Funding Ledger</h2></div>
          {ledger.length === 0 ? <div className="empty-state">No ledger entries yet.</div> : <div style={{ overflowX: 'auto' }}><table><thead><tr><th>Time</th><th>Type</th><th>Amount</th><th>Balance</th><th>Reference</th><th>Notes</th></tr></thead><tbody>{ledger.map(entry => <tr key={entry.entryId}><td>{formatIstDateTime(entry.createdAtUtc)}</td><td><span className="badge">{enumText(entry.entryType, LEDGER_LABELS)}</span></td><td className={`mono ${entry.amountInr >= 0 ? 'pos' : 'neg'}`}>{formatInr(entry.amountInr, true)}</td><td className="mono">{formatInr(entry.balanceAfterInr)}</td><td>{entry.reference}</td><td>{entry.notes ?? '—'}</td></tr>)}</tbody></table></div>}
        </div>
        <div className="card"><div className="card-header"><h2 className="card-title">Portfolio Positions ({positions.length})</h2></div>
          {positions.length === 0 ? <div className="empty-state">No positions recorded for this portfolio yet.</div> : <div style={{ overflowX: 'auto' }}><table><thead><tr><th>Opened</th><th>Symbol</th><th>Dir</th><th>Qty</th><th>Entry</th><th>Exit</th><th>Status</th><th>Realized P&L</th><th>Strategy</th></tr></thead><tbody>{positions.map(pos => <tr key={pos.positionId}><td>{formatIstDateTime(pos.openedAtUtc)}</td><td className="mono">{pos.tradingSymbol}</td><td><span className="badge">{pos.direction}</span></td><td className="mono">{pos.isClosed ? pos.initialQuantity : `${pos.remainingQuantity}/${pos.initialQuantity}`}</td><td className="mono">{pos.entryPrice.toFixed(2)}</td><td className="mono">{pos.exitPrice != null ? pos.exitPrice.toFixed(2) : '—'}</td><td><span className={`badge ${pos.isClosed ? '' : 'badge-ok'}`}>{pos.isClosed ? (pos.exitReason ?? 'Closed') : 'Open'}</span></td><td className={`mono ${pos.realizedPnlInr >= 0 ? 'pos' : 'neg'}`}>{formatInr(pos.realizedPnlInr, true)}</td><td>{pos.strategyName ?? '—'}</td></tr>)}</tbody></table></div>}
        </div>
        <div className="card"><div className="card-header"><h2 className="card-title">Portfolio Orders ({orders.length})</h2></div>
          {orders.length === 0 ? <div className="empty-state">No orders recorded for this portfolio yet.</div> : <div style={{ overflowX: 'auto' }}><table><thead><tr><th>Time</th><th>Symbol</th><th>Side</th><th>Type</th><th>Qty</th><th>Req Price</th><th>Fill Price</th><th>Status</th><th>Mode</th></tr></thead><tbody>{orders.map(ord => <tr key={ord.auditId}><td>{formatIstDateTime(ord.createdAtUtc)}</td><td className="mono">{ord.tradingSymbol}</td><td><span className="badge">{ord.side}</span></td><td>{ord.orderType}</td><td className="mono">{ord.quantity}</td><td className="mono">{ord.requestedPrice.toFixed(2)}</td><td className="mono">{ord.fillPrice != null ? ord.fillPrice.toFixed(2) : '—'}</td><td><span className="badge">{ord.status}</span></td><td>{ord.executionMode}</td></tr>)}</tbody></table></div>}
        </div>
      </> : <div className="card empty-state">Select or create a portfolio to view its capital, risk, and ledger.</div>}
    </div>
  );
};
