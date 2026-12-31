import React, { useEffect, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Eye, EyeOff, KeyRound, Save, Settings2, ShieldAlert } from 'lucide-react';
import type { ConfigResponse } from '../types';
import { TimestampBadge } from './Infographics';

type SectionKey = 'risk' | 'trading' | 'strategy' | 'dhan' | 'telegramAi' | 'nseUme' | 'dashboardInfra';

const SECTIONS: Array<{ key: SectionKey; label: string }> = [
  { key: 'risk', label: 'Risk Gate' },
  { key: 'trading', label: 'Trading & Schedule' },
  { key: 'strategy', label: 'Strategy' },
  { key: 'dhan', label: 'DhanHQ & Token' },
  { key: 'telegramAi', label: 'Telegram & AI' },
  { key: 'nseUme', label: 'NSE MCP & Feeds' },
  { key: 'dashboardInfra', label: 'Dashboard & Infra' },
];

interface Props {
  config?: ConfigResponse;
  nowMs: number;
}

const SecretInput: React.FC<{
  label: string;
  masked?: string | null;
  hasValue?: boolean;
  value: string;
  cleared: boolean;
  onChange: (val: string) => void;
  onToggleClear: () => void;
  hint?: string;
}> = ({ label, masked, hasValue, value, cleared, onChange, onToggleClear, hint }) => {
  const [show, setShow] = useState(false);
  return (
    <div className="kv-item" style={{ display: 'flex', flexDirection: 'column', gap: 5 }}>
      <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 6 }}>
        <label className="kv-key" style={{ display: 'flex', alignItems: 'center', gap: 5 }}>
          <KeyRound size={11} className="warn" /> {label}
        </label>
        <div style={{ display: 'flex', gap: 5, alignItems: 'center' }}>
          <span className={`badge ${cleared ? 'red' : hasValue ? 'green' : ''}`} style={{ fontSize: 10 }}>
            {cleared ? 'WILL CLEAR' : hasValue ? `SET (${masked ?? '••••'})` : 'NOT SET'}
          </span>
          {hasValue && (
            <button type="button" className="btn btn-sm" style={{ padding: '2px 6px', fontSize: 10 }} onClick={onToggleClear}>
              {cleared ? 'Undo' : 'Clear'}
            </button>
          )}
        </div>
      </div>
      <div style={{ display: 'flex', gap: 6 }}>
        <input
          type={show ? 'text' : 'password'}
          className="input mono"
          style={{ flex: 1 }}
          disabled={cleared}
          autoComplete="new-password"
          placeholder={hasValue ? `${masked ?? '••••'} (leave blank to keep)` : 'Enter secret / token'}
          value={value}
          onChange={(e) => onChange(e.target.value)}
        />
        <button type="button" className="btn btn-sm" onClick={() => setShow((s) => !s)} title={show ? 'Hide' : 'Show typed value'}>
          {show ? <EyeOff size={13} /> : <Eye size={13} />}
        </button>
      </div>
      {hint && <span style={{ fontSize: 10.5, color: 'var(--text-muted)' }}>{hint}</span>}
    </div>
  );
};

const TextField: React.FC<{
  label: string;
  value: string | number;
  type?: 'text' | 'number' | 'time';
  step?: string;
  min?: number;
  max?: number;
  disabled?: boolean;
  hint?: string;
  onChange: (val: string) => void;
}> = ({ label, value, type = 'text', step, min, max, disabled, hint, onChange }) => (
  <div className="kv-item" style={{ display: 'flex', flexDirection: 'column', gap: 5 }}>
    <label className="kv-key">{label}</label>
    <input
      type={type}
      step={step}
      min={min}
      max={max}
      disabled={disabled}
      className="input mono"
      value={value}
      onChange={(e) => onChange(e.target.value)}
    />
    {hint && <span style={{ fontSize: 10.5, color: 'var(--text-muted)' }}>{hint}</span>}
  </div>
);

const SelectField: React.FC<{
  label: string;
  value: string;
  options: string[];
  onChange: (val: string) => void;
}> = ({ label, value, options, onChange }) => (
  <div className="kv-item" style={{ display: 'flex', flexDirection: 'column', gap: 5 }}>
    <label className="kv-key">{label}</label>
    <select className="input mono" value={value} onChange={(e) => onChange(e.target.value)}>
      {options.map((option) => <option key={option} value={option}>{option}</option>)}
    </select>
  </div>
);

const ToggleField: React.FC<{
  label: string;
  checked: boolean;
  hint?: string;
  danger?: boolean;
  onChange: (val: boolean) => void;
}> = ({ label, checked, hint, danger, onChange }) => (
  <div className="kv-item" style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 10 }}>
    <div>
      <div className="kv-key">{label}</div>
      {hint && <div style={{ fontSize: 10.5, color: 'var(--text-muted)', marginTop: 2 }}>{hint}</div>}
    </div>
    <button
      type="button"
      className={`btn btn-sm ${checked ? (danger ? 'btn-danger' : 'btn-primary') : ''}`}
      onClick={() => onChange(!checked)}
    >
      {checked ? 'ON' : 'OFF'}
    </button>
  </div>
);

const toNum = (v: unknown, fallback = 0): number => (typeof v === 'number' && !Number.isNaN(v) ? v : Number(v) || fallback);
const toStr = (v: unknown, fallback = ''): string => (typeof v === 'string' ? v : v === null || v === undefined ? fallback : String(v));
const toBool = (v: unknown, fallback = false): boolean => (typeof v === 'boolean' ? v : fallback);
const toArrCsv = (v: unknown): string => (Array.isArray(v) ? v.join(', ') : toStr(v));
const csvToArr = (s: string): string[] => s.split(',').map((x) => x.trim()).filter(Boolean);

export const RuntimeConfigEditor: React.FC<Props> = ({ config, nowMs }) => {
  const queryClient = useQueryClient();
  const [section, setSection] = useState<SectionKey>('risk');
  const [saving, setSaving] = useState(false);
  const [msg, setMsg] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);
  const [confirmLive, setConfirmLive] = useState('');

  // Editable draft state per section
  const [trading, setTrading] = useState<Record<string, any>>({});
  const [risk, setRisk] = useState<Record<string, any>>({});
  const [strategy, setStrategy] = useState<Record<string, any>>({});
  const [dhan, setDhan] = useState<Record<string, any>>({});
  const [telegram, setTelegram] = useState<Record<string, any>>({});
  const [ai, setAi] = useState<Record<string, any>>({});
  const [nseMcp, setNseMcp] = useState<Record<string, any>>({});
  const [ume, setUme] = useState<Record<string, any>>({});
  const [dashboard, setDashboard] = useState<Record<string, any>>({});
  const [infra, setInfra] = useState<Record<string, any>>({});

  // Secret input drafts (always start blank; only sent if user types a new value or clicks Clear)
  const [secrets, setSecrets] = useState<Record<string, string>>({});
  const [clears, setClears] = useState<Record<string, boolean>>({});

  useEffect(() => {
    if (!config) return;
    const t = config.trading as Record<string, any>;
    const r = config.risk as Record<string, any>;
    const s = config.strategy as Record<string, any>;
    const d = (config.integrations.dhan ?? {}) as Record<string, any>;
    const tg = (config.integrations.telegram ?? {}) as Record<string, any>;
    const a = (config.integrations.ai ?? {}) as Record<string, any>;
    const mcp = ((config.integrations as any).nseMcp ?? {}) as Record<string, any>;
    const u = ((config.integrations as any).universalEngine ?? {}) as Record<string, any>;
    const db = (config.integrations.dashboard ?? {}) as Record<string, any>;
    const inf = (config.integrations.infrastructure ?? {}) as Record<string, any>;

    setTrading({
      executionMode: toStr(t.executionMode, 'PAPER'),
      primaryUnderlying: toStr(t.primaryUnderlying, 'NIFTY'),
      primarySpotSecurityId: toStr(t.primarySpotSecurityId, '13'),
      primarySpotSegment: toStr(t.primarySpotSegment, 'IDX_I'),
      indiaVixSecurityId: toStr(t.indiaVixSecurityId, '21'),
      bankNiftySecurityId: toStr(t.bankNiftySecurityId, '25'),
      defaultNiftyLotSize: toNum(t.defaultNiftyLotSize, 65),
      enableStockBasket: toBool(t.enableStockBasket),
      stockBasketSymbols: toArrCsv(t.stockBasketSymbols),
      proposalTtlSeconds: toNum(t.proposalTtlSeconds, 180),
      optionChainPollIntervalSeconds: toNum(t.optionChainPollIntervalSeconds, 60),
      scripMasterSyncTimeIst: toStr(t.scripMasterSyncTimeIst, '08:30'),
      tokenHealthCheckTimeIst: toStr(t.tokenHealthCheckTimeIst, '08:40'),
      hardSquareOffTimeIst: toStr(t.hardSquareOffTimeIst, '15:15'),
      autoExecuteInPaperMode: toBool(t.autoExecuteInPaperMode, true),
      autoExecuteInLiveMode: toBool(t.autoExecuteInLiveMode, false),
      autoExecuteScannerSignals: toBool(t.autoExecuteScannerSignals, false),
      notifyTelegramOnAllSignals: toBool(t.notifyTelegramOnAllSignals, true),
    });

    setRisk({
      capitalInr: toNum(r.capitalInr, 200000),
      maxRiskPerTradePct: toNum(r.maxRiskPerTradePct, 0.015),
      perTradeCapitalPct: toNum(r.perTradeCapitalPct, 0.25),
      maxDailyDrawdownPct: toNum(r.maxDailyDrawdownPct, 0.04),
      maxSlippagePct: toNum(r.maxSlippagePct, 0.03),
      maxConsecutiveLosses: toNum(r.maxConsecutiveLosses, 2),
      maxOpenPositions: toNum(r.maxOpenPositions, 5),
      symbolCooldownMinutes: toNum(r.symbolCooldownMinutes, 30),
      allowOneLotFloorOverride: toBool(r.allowOneLotFloorOverride, true),
      backtestCostPerLotRoundTripInr: toNum(r.backtestCostPerLotRoundTripInr, 100),
      maximumTotalLossPerTradeInr: toNum(r.maximumTotalLossPerTradeInr, 0),
      preferredOptionStopPoints: toNum(r.preferredOptionStopPoints, 20),
      minimumRewardRisk: toNum(r.minimumRewardRisk, 2),
      includeChargesInRisk: toBool(r.includeChargesInRisk, true),
      includeSlippageInRisk: toBool(r.includeSlippageInRisk, true),
      aiApprovalMode: toStr(r.aiApprovalMode, 'BlockOnReject'),
      enableAiDisagreementGate: toBool(r.enableAiDisagreementGate, true),
      minimumAiConfidenceScore: toNum(r.minimumAiConfidenceScore, 7),
      blockOnAiFallback: toBool(r.blockOnAiFallback, true),
      aiHistoricalFeedbackEnabled: toBool(r.aiHistoricalFeedbackEnabled, true),
      aiHistoricalFeedbackMinimumSamples: toNum(r.aiHistoricalFeedbackMinimumSamples, 20),
      aiHistoricalFeedbackLookbackTrades: toNum(r.aiHistoricalFeedbackLookbackTrades, 200),
    });

    setStrategy({
      name: toStr(s.name, 'VSqueezeOptionStrategy'),
      morningWindowStartIst: toStr(s.morningWindowStartIst, '09:30'),
      morningWindowEndIst: toStr(s.morningWindowEndIst, '11:15'),
      afternoonWindowStartIst: toStr(s.afternoonWindowStartIst, '13:30'),
      afternoonWindowEndIst: toStr(s.afternoonWindowEndIst, '14:45'),
      bollingerPeriod: toNum(s.bollingerPeriod, 20),
      bollingerStdDev: toNum(s.bollingerStdDev, 2),
      keltnerPeriod: toNum(s.keltnerPeriod, 20),
      keltnerAtrMultiplier: toNum(s.keltnerAtrMultiplier, 1.5),
      emaTrendPeriod: toNum(s.emaTrendPeriod, 20),
      emaRunnerPeriod: toNum(s.emaRunnerPeriod, 9),
      volumeSmaPeriod: toNum(s.volumeSmaPeriod, 20),
      atrPeriod: toNum(s.atrPeriod, 5),
      minConsecutiveSqueezeBars: toNum(s.minConsecutiveSqueezeBars, 3),
      squeezeLookbackBars: toNum(s.squeezeLookbackBars, 6),
      longCandleCloseMinRatio: toNum(s.longCandleCloseMinRatio, 0.7),
      shortCandleCloseMaxRatio: toNum(s.shortCandleCloseMaxRatio, 0.3),
      minRvol: toNum(s.minRvol, 1.8),
      explosiveRvol: toNum(s.explosiveRvol, 2.2),
      oiAdditionDominanceRatio: toNum(s.oiAdditionDominanceRatio, 1.5),
      oiLookbackMinutes: toNum(s.oiLookbackMinutes, 15),
      lowVixThreshold: toNum(s.lowVixThreshold, 11),
      blockTradesBelowLowVix: toBool(s.blockTradesBelowLowVix, false),
      highVixThreshold: toNum(s.highVixThreshold, 24),
      highVixStopWidenFactor: toNum(s.highVixStopWidenFactor, 1.25),
      minOptionOpenInterest: toNum(s.minOptionOpenInterest, 50000),
      maxBidAskSpreadPct: toNum(s.maxBidAskSpreadPct, 0.005),
    });

    setDhan({
      clientId: toStr(d.clientId),
      restBaseUrl: toStr(d.restBaseUrl, 'https://api.dhan.co/v2'),
      marketFeedWsUrl: toStr(d.marketFeedWsUrl, 'wss://api-feed.dhan.co'),
      orderUpdateWsUrl: toStr(d.orderUpdateWsUrl, 'wss://api-order-update.dhan.co'),
      scripMasterCsvUrl: toStr(d.scripMasterCsvUrl),
      orderRateLimitPerSecond: toNum(d.orderRateLimitPerSecond, 10),
      dataRateLimitPerSecond: toNum(d.dataRateLimitPerSecond, 5),
      optionChainMinIntervalMs: toNum(d.optionChainMinIntervalMs, 3100),
      wsHeartbeatWatchdogSeconds: toNum(d.wsHeartbeatWatchdogSeconds, 15),
      httpTimeoutSeconds: toNum(d.httpTimeoutSeconds, 10),
      useStopLossLimitOnOptions: toBool(d.useStopLossLimitOnOptions, true),
      stopLossLimitBufferPct: toNum(d.stopLossLimitBufferPct, 0.02),
    });

    setTelegram({
      ownerChatId: toNum(tg.ownerChatId, 0),
      pollingMode: toStr(tg.pollingMode, 'Auto'),
      webhookPath: toStr(tg.webhookPath, '/api/telegram/webhook'),
    });

    setAi({
      enabled: toBool(a.enabled, true),
      provider: toStr(a.provider, 'OpenAI'),
      modelId: toStr(a.modelId, 'gpt-4o-mini'),
      endpoint: toStr(a.endpoint),
      timeoutSeconds: toNum(a.timeoutSeconds, 5),
    });

    setNseMcp({
      enabled: toBool(mcp.enabled, true),
      bhavcopyEndpoint: toStr(mcp.bhavcopyEndpoint, 'https://mcp.nseindia.in/bhavcopy/cm/mcp'),
      marketLiveEndpoint: toStr(mcp.marketLiveEndpoint, 'https://mcp.nseindia.in/cmmkt/mcp'),
      timeoutSeconds: toNum(mcp.timeoutSeconds, 15),
      minRequestIntervalMs: toNum(mcp.minRequestIntervalMs, 500),
      useAsFallbackForDhan: toBool(mcp.useAsFallbackForDhan, true),
      bhavcopySyncTimeIst: toStr(mcp.bhavcopySyncTimeIst, '17:00'),
      cacheTtlSeconds: toNum(mcp.cacheTtlSeconds, 60),
    });

    setUme({
      enableBackgroundSchedulers: toBool(u.enableBackgroundSchedulers, true),
      scannersRecommendationsOnly: toBool(u.scannersRecommendationsOnly, true),
      maxQuoteAgeSeconds: toNum(u.maxQuoteAgeSeconds, 60),
      maxOptionChainAgeSeconds: toNum(u.maxOptionChainAgeSeconds, 300),
      maxCandleDelaySeconds: toNum(u.maxCandleDelaySeconds, 90),
      maxNewsAgeHours: toNum(u.maxNewsAgeHours, 24),
      providerHealthIntervalSeconds: toNum(u.providerHealthIntervalSeconds, 60),
      liveScannerIntervalSeconds: toNum(u.liveScannerIntervalSeconds, 120),
      newsPollIntervalSeconds: toNum(u.newsPollIntervalSeconds, 600),
      macroPollIntervalSeconds: toNum(u.macroPollIntervalSeconds, 900),
      defaultEquityUniverse: toArrCsv(u.defaultEquityUniverse),
      rssFeeds: toArrCsv(u.rssFeeds),
      newsApiBaseUrl: toStr(u.newsApiBaseUrl, 'https://newsapi.org/v2'),
      enableEcbFxFeed: toBool(u.enableEcbFxFeed, true),
      notifyTelegramOnScannerSignals: toBool(u.notifyTelegramOnScannerSignals, true),
      scannerTelegramCooldownSeconds: toNum(u.scannerTelegramCooldownSeconds, 300),
    });

    setDashboard({
      requireAuthForReads: toBool(db.requireAuthForReads, true),
      streamIntervalSeconds: toNum(db.streamIntervalSeconds, 2),
    });

    setInfra({
      autoMigrateDatabase: toBool(inf.autoMigrateDatabase, true),
      proposalSweeperIntervalSeconds: toNum(inf.proposalSweeperIntervalSeconds, 15),
    });
  }, [config]);

  const setSecret = (k: string, v: string) => setSecrets((prev) => ({ ...prev, [k]: v }));
  const toggleClear = (k: string) => setClears((prev) => ({ ...prev, [k]: !prev[k] }));

  const savePatch = async (label: string, patch: Record<string, unknown>, secretKeys: string[] = []) => {
    setSaving(true);
    setMsg(null);
    try {
      const res = await fetch('/api/v1/config', {
        method: 'PUT',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ ...patch, confirmLivePhrase: confirmLive.trim() || undefined }),
      });
      const json = await res.json().catch(() => ({}));
      if (!res.ok) {
        throw new Error(json.error ?? `${res.status} ${res.statusText}`);
      }
      if (json.config) {
        queryClient.setQueryData(['config'], json.config);
      }
      queryClient.invalidateQueries({ queryKey: ['overview'] });
      queryClient.invalidateQueries({ queryKey: ['execution-settings'] });
      queryClient.invalidateQueries({ queryKey: ['health'] });
      queryClient.invalidateQueries({ queryKey: ['funds'] });
      setConfirmLive('');
      if (secretKeys.length > 0) {
        setSecrets((prev) => {
          const next = { ...prev };
          secretKeys.forEach((k) => { delete next[k]; });
          return next;
        });
        setClears((prev) => {
          const next = { ...prev };
          secretKeys.forEach((k) => { delete next[k]; });
          return next;
        });
      }
      setMsg({ kind: 'ok', text: `${label} saved & applied immediately (persisted in Redis).${json.dhanCredentialsChanged ? ' Funds cache cleared — click Sync Market Data if updating Dhan token.' : ''}` });
    } catch (err) {
      setMsg({ kind: 'err', text: err instanceof Error ? err.message : 'Failed saving settings' });
    } finally {
      setSaving(false);
    }
  };

  if (!config) {
    return (
      <div className="card">
        <div className="empty-state">Loading editable runtime configuration…</div>
      </div>
    );
  }

  const dMeta = (config.integrations.dhan ?? {}) as Record<string, any>;
  const tgMeta = (config.integrations.telegram ?? {}) as Record<string, any>;
  const aiMeta = (config.integrations.ai ?? {}) as Record<string, any>;
  const uMeta = ((config.integrations as any).universalEngine ?? {}) as Record<string, any>;
  const dbMeta = (config.integrations.dashboard ?? {}) as Record<string, any>;
  const infMeta = (config.integrations.infrastructure ?? {}) as Record<string, any>;

  return (
    <div className="card">
      <div className="card-header" style={{ flexWrap: 'wrap', gap: 10 }}>
        <div>
          <h2 className="card-title"><Settings2 size={15} className="info" /> All Application Settings &amp; Tokens (Editable — Only Secrets Masked)</h2>
          <div className="card-subtitle">
            Every change takes effect immediately in memory and persists across restarts in Redis. Secrets are never returned in plaintext.
          </div>
        </div>
        <TimestampBadge utc={(config as any).updatedAtUtc ?? config.generatedAtUtc} nowMs={nowMs} prefix="Saved" />
      </div>

      {/* Section Tabs */}
      <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, marginBottom: 14 }}>
        {SECTIONS.map((s) => (
          <button
            key={s.key}
            type="button"
            className={`btn btn-sm ${section === s.key ? 'btn-primary' : ''}`}
            onClick={() => { setSection(s.key); setMsg(null); }}
          >
            {s.label}
          </button>
        ))}
      </div>

      {msg && (
        <div className={`banner ${msg.kind === 'ok' ? 'info' : 'danger'}`} style={{ marginBottom: 14, padding: '9px 12px', fontSize: 12 }}>
          {msg.text}
        </div>
      )}

      {/* 1. RISK GATE */}
      {section === 'risk' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
          <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))' }}>
            <TextField label="Max Open Positions (Risk Gate)" type="number" min={1} max={50} value={risk.maxOpenPositions ?? 5} hint="Default: 5 concurrent trades allowed" onChange={(v) => setRisk({ ...risk, maxOpenPositions: Number(v) })} />
            <TextField label="Capital (INR)" type="number" min={1000} value={risk.capitalInr ?? 200000} onChange={(v) => setRisk({ ...risk, capitalInr: Number(v) })} />
            <TextField label="Max Risk Per Trade (fraction)" type="number" step="0.001" min={0.001} max={0.25} value={risk.maxRiskPerTradePct ?? 0.015} hint="0.015 = 1.5%" onChange={(v) => setRisk({ ...risk, maxRiskPerTradePct: Number(v) })} />
            <TextField
              label="Per Trade Capital % (max 25%)"
              type="number"
              step="1"
              min={1}
              max={25}
              value={Math.round(Number(risk.perTradeCapitalPct ?? 0.25) * 10000) / 100}
              hint={`Max 25% of Capital (₹${Math.round(Number(risk.capitalInr ?? 200000) * Math.min(0.25, Math.max(0.01, Number(risk.perTradeCapitalPct ?? 0.25)))).toLocaleString('en-IN')}/trade)`}
              onChange={(v) => {
                const pct = Math.min(25, Math.max(1, Number(v) || 1));
                setRisk({ ...risk, perTradeCapitalPct: Math.round(pct * 100) / 10000 });
              }}
            />
            <TextField label="Max Daily Drawdown (fraction)" type="number" step="0.005" min={0.005} max={0.5} value={risk.maxDailyDrawdownPct ?? 0.04} hint="0.04 = 4.0%" onChange={(v) => setRisk({ ...risk, maxDailyDrawdownPct: Number(v) })} />
            <TextField label="Max Slippage (fraction)" type="number" step="0.005" min={0} max={0.25} value={risk.maxSlippagePct ?? 0.03} hint="0.03 = 3.0%" onChange={(v) => setRisk({ ...risk, maxSlippagePct: Number(v) })} />
            <TextField label="Max Consecutive Losses" type="number" min={1} max={20} value={risk.maxConsecutiveLosses ?? 2} onChange={(v) => setRisk({ ...risk, maxConsecutiveLosses: Number(v) })} />
            <TextField label="Symbol Cooldown (minutes)" type="number" min={0} max={1440} value={risk.symbolCooldownMinutes ?? 30} onChange={(v) => setRisk({ ...risk, symbolCooldownMinutes: Number(v) })} />
            <TextField label="Backtest Cost / Lot (INR)" type="number" min={0} value={risk.backtestCostPerLotRoundTripInr ?? 100} onChange={(v) => setRisk({ ...risk, backtestCostPerLotRoundTripInr: Number(v) })} />
            <TextField label="Hard Max Loss / Trade Override (INR)" type="number" min={0} value={risk.maximumTotalLossPerTradeInr ?? 0} hint="0 = derive from Capital * Risk%" onChange={(v) => setRisk({ ...risk, maximumTotalLossPerTradeInr: Number(v) })} />
            <TextField label="Preferred Option Stop Points" type="number" min={1} value={risk.preferredOptionStopPoints ?? 20} onChange={(v) => setRisk({ ...risk, preferredOptionStopPoints: Number(v) })} />
            <TextField label="Minimum Reward:Risk Ratio" type="number" step="0.1" min={0.5} value={risk.minimumRewardRisk ?? 2} onChange={(v) => setRisk({ ...risk, minimumRewardRisk: Number(v) })} />
            <ToggleField label="Allow 1-Lot Floor Override" checked={!!risk.allowOneLotFloorOverride} onChange={(v) => setRisk({ ...risk, allowOneLotFloorOverride: v })} />
            <ToggleField label="Include Charges in Risk" checked={!!risk.includeChargesInRisk} onChange={(v) => setRisk({ ...risk, includeChargesInRisk: v })} />
            <ToggleField label="Include Slippage in Risk" checked={!!risk.includeSlippageInRisk} onChange={(v) => setRisk({ ...risk, includeSlippageInRisk: v })} />
            <SelectField label="AI Approval Mode" value={risk.aiApprovalMode ?? 'BlockOnReject'} options={['Disabled', 'Advisory', 'BlockOnReject', 'RequireApproval']} onChange={(v) => setRisk({ ...risk, aiApprovalMode: v })} />
            <TextField label="Minimum AI Confidence (1-10)" type="number" min={1} max={10} value={risk.minimumAiConfidenceScore ?? 7} hint="Default: 7/10" onChange={(v) => setRisk({ ...risk, minimumAiConfidenceScore: Number(v) })} />
            <ToggleField label="Block AI/Deterministic Disagreement" checked={!!risk.enableAiDisagreementGate} onChange={(v) => setRisk({ ...risk, enableAiDisagreementGate: v })} />
            <ToggleField label="Block Deterministic AI Fallback" checked={!!risk.blockOnAiFallback} onChange={(v) => setRisk({ ...risk, blockOnAiFallback: v })} />
            <ToggleField label="Enable Historical AI Calibration" checked={!!risk.aiHistoricalFeedbackEnabled} onChange={(v) => setRisk({ ...risk, aiHistoricalFeedbackEnabled: v })} />
            <TextField label="Calibration Minimum Samples" type="number" min={1} max={10000} value={risk.aiHistoricalFeedbackMinimumSamples ?? 20} onChange={(v) => setRisk({ ...risk, aiHistoricalFeedbackMinimumSamples: Number(v) })} />
            <TextField label="Calibration Lookback Trades" type="number" min={1} max={10000} value={risk.aiHistoricalFeedbackLookbackTrades ?? 200} onChange={(v) => setRisk({ ...risk, aiHistoricalFeedbackLookbackTrades: Number(v) })} />
          </div>
          <div style={{ display: 'flex', justifyContent: 'flex-end' }}>
            <button className="btn btn-primary" disabled={saving} onClick={() => savePatch('Risk Gate settings', { risk })}>
              <Save size={14} /> Save Risk Gate Settings
            </button>
          </div>
        </div>
      )}

      {/* 2. TRADING & SCHEDULE */}
      {section === 'trading' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
          <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))' }}>
            <div className="kv-item" style={{ display: 'flex', flexDirection: 'column', gap: 5 }}>
              <label className="kv-key">Execution Mode</label>
              <select className="input mono" value={trading.executionMode ?? 'PAPER'} onChange={(e) => setTrading({ ...trading, executionMode: e.target.value })}>
                <option value="PAPER">PAPER (Simulated Only)</option>
                <option value="LIVE">LIVE (Real Broker)</option>
              </select>
            </div>
            <TextField label="Primary Underlying" value={trading.primaryUnderlying ?? 'NIFTY'} onChange={(v) => setTrading({ ...trading, primaryUnderlying: v.toUpperCase() })} />
            <TextField label="Primary Spot Security ID" value={trading.primarySpotSecurityId ?? '13'} onChange={(v) => setTrading({ ...trading, primarySpotSecurityId: v })} />
            <TextField label="Primary Spot Segment" value={trading.primarySpotSegment ?? 'IDX_I'} onChange={(v) => setTrading({ ...trading, primarySpotSegment: v.toUpperCase() })} />
            <TextField label="India VIX Security ID" value={trading.indiaVixSecurityId ?? '21'} onChange={(v) => setTrading({ ...trading, indiaVixSecurityId: v })} />
            <TextField label="Bank Nifty Security ID" value={trading.bankNiftySecurityId ?? '25'} onChange={(v) => setTrading({ ...trading, bankNiftySecurityId: v })} />
            <TextField label="Default NIFTY Lot Size" type="number" min={1} value={trading.defaultNiftyLotSize ?? 65} onChange={(v) => setTrading({ ...trading, defaultNiftyLotSize: Number(v) })} />
            <TextField label="Proposal TTL (seconds)" type="number" min={15} max={3600} value={trading.proposalTtlSeconds ?? 180} onChange={(v) => setTrading({ ...trading, proposalTtlSeconds: Number(v) })} />
            <TextField label="Option Chain Poll (seconds)" type="number" min={15} max={600} value={trading.optionChainPollIntervalSeconds ?? 60} onChange={(v) => setTrading({ ...trading, optionChainPollIntervalSeconds: Number(v) })} />
            <TextField label="Scrip Sync Time (IST)" type="time" value={trading.scripMasterSyncTimeIst ?? '08:30'} onChange={(v) => setTrading({ ...trading, scripMasterSyncTimeIst: v })} />
            <TextField label="Token Check Time (IST)" type="time" value={trading.tokenHealthCheckTimeIst ?? '08:40'} onChange={(v) => setTrading({ ...trading, tokenHealthCheckTimeIst: v })} />
            <TextField label="Hard Square-Off (IST)" type="time" value={trading.hardSquareOffTimeIst ?? '15:15'} onChange={(v) => setTrading({ ...trading, hardSquareOffTimeIst: v })} />
            <ToggleField label="Enable Stock Basket" checked={!!trading.enableStockBasket} onChange={(v) => setTrading({ ...trading, enableStockBasket: v })} />
            <ToggleField label="Auto-Execute in Paper" checked={!!trading.autoExecuteInPaperMode} onChange={(v) => setTrading({ ...trading, autoExecuteInPaperMode: v })} />
            <ToggleField label="Auto-Execute in Live" danger checked={!!trading.autoExecuteInLiveMode} onChange={(v) => setTrading({ ...trading, autoExecuteInLiveMode: v })} />
            <ToggleField label="Auto-Execute Scanners" checked={!!trading.autoExecuteScannerSignals} onChange={(v) => setTrading({ ...trading, autoExecuteScannerSignals: v })} />
            <ToggleField label="Notify Telegram All Signals" checked={!!trading.notifyTelegramOnAllSignals} onChange={(v) => setTrading({ ...trading, notifyTelegramOnAllSignals: v })} />
          </div>
          <TextField label="Stock Basket Symbols (comma-separated)" value={trading.stockBasketSymbols ?? ''} onChange={(v) => setTrading({ ...trading, stockBasketSymbols: v })} />
          <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 10 }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
              <ShieldAlert size={14} className="warn" />
              <input className="input mono" style={{ width: 250 }} placeholder="Type ENABLE LIVE if turning on Live" value={confirmLive} onChange={(e) => setConfirmLive(e.target.value)} />
            </div>
            <button
              className="btn btn-primary"
              disabled={saving}
              onClick={() =>
                savePatch('Trading & Schedule settings', {
                  trading: { ...trading, stockBasketSymbols: csvToArr(trading.stockBasketSymbols ?? '') },
                })
              }
            >
              <Save size={14} /> Save Trading Settings
            </button>
          </div>
        </div>
      )}

      {/* 3. STRATEGY */}
      {section === 'strategy' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
          <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))' }}>
            <TextField label="Strategy Name" value={strategy.name ?? 'VSqueezeOptionStrategy'} onChange={(v) => setStrategy({ ...strategy, name: v })} />
            <TextField label="Morning Start (IST)" type="time" value={strategy.morningWindowStartIst ?? '09:30'} onChange={(v) => setStrategy({ ...strategy, morningWindowStartIst: v })} />
            <TextField label="Morning End (IST)" type="time" value={strategy.morningWindowEndIst ?? '11:15'} onChange={(v) => setStrategy({ ...strategy, morningWindowEndIst: v })} />
            <TextField label="Afternoon Start (IST)" type="time" value={strategy.afternoonWindowStartIst ?? '13:30'} onChange={(v) => setStrategy({ ...strategy, afternoonWindowStartIst: v })} />
            <TextField label="Afternoon End (IST)" type="time" value={strategy.afternoonWindowEndIst ?? '14:45'} onChange={(v) => setStrategy({ ...strategy, afternoonWindowEndIst: v })} />
            <TextField label="Bollinger Period" type="number" min={2} max={200} value={strategy.bollingerPeriod ?? 20} onChange={(v) => setStrategy({ ...strategy, bollingerPeriod: Number(v) })} />
            <TextField label="Bollinger StdDev" type="number" step="0.1" value={strategy.bollingerStdDev ?? 2} onChange={(v) => setStrategy({ ...strategy, bollingerStdDev: Number(v) })} />
            <TextField label="Keltner Period" type="number" min={2} max={200} value={strategy.keltnerPeriod ?? 20} onChange={(v) => setStrategy({ ...strategy, keltnerPeriod: Number(v) })} />
            <TextField label="Keltner ATR Mult" type="number" step="0.1" value={strategy.keltnerAtrMultiplier ?? 1.5} onChange={(v) => setStrategy({ ...strategy, keltnerAtrMultiplier: Number(v) })} />
            <TextField label="EMA Trend Period" type="number" min={2} max={200} value={strategy.emaTrendPeriod ?? 20} onChange={(v) => setStrategy({ ...strategy, emaTrendPeriod: Number(v) })} />
            <TextField label="EMA Runner Period" type="number" min={2} max={200} value={strategy.emaRunnerPeriod ?? 9} onChange={(v) => setStrategy({ ...strategy, emaRunnerPeriod: Number(v) })} />
            <TextField label="Volume SMA Period" type="number" min={2} max={200} value={strategy.volumeSmaPeriod ?? 20} onChange={(v) => setStrategy({ ...strategy, volumeSmaPeriod: Number(v) })} />
            <TextField label="ATR Period" type="number" min={2} max={100} value={strategy.atrPeriod ?? 5} onChange={(v) => setStrategy({ ...strategy, atrPeriod: Number(v) })} />
            <TextField label="Min Squeeze Bars" type="number" min={1} max={50} value={strategy.minConsecutiveSqueezeBars ?? 3} onChange={(v) => setStrategy({ ...strategy, minConsecutiveSqueezeBars: Number(v) })} />
            <TextField label="Squeeze Lookback Bars" type="number" min={1} max={50} value={strategy.squeezeLookbackBars ?? 6} onChange={(v) => setStrategy({ ...strategy, squeezeLookbackBars: Number(v) })} />
            <TextField label="Long Close Min Ratio" type="number" step="0.05" min={0} max={1} value={strategy.longCandleCloseMinRatio ?? 0.7} onChange={(v) => setStrategy({ ...strategy, longCandleCloseMinRatio: Number(v) })} />
            <TextField label="Short Close Max Ratio" type="number" step="0.05" min={0} max={1} value={strategy.shortCandleCloseMaxRatio ?? 0.3} onChange={(v) => setStrategy({ ...strategy, shortCandleCloseMaxRatio: Number(v) })} />
            <TextField label="Min RVOL" type="number" step="0.1" min={0} max={20} value={strategy.minRvol ?? 1.8} onChange={(v) => setStrategy({ ...strategy, minRvol: Number(v) })} />
            <TextField label="Explosive RVOL" type="number" step="0.1" min={0} max={20} value={strategy.explosiveRvol ?? 2.2} onChange={(v) => setStrategy({ ...strategy, explosiveRvol: Number(v) })} />
            <TextField label="OI Dominance Ratio" type="number" step="0.1" min={1} value={strategy.oiAdditionDominanceRatio ?? 1.5} onChange={(v) => setStrategy({ ...strategy, oiAdditionDominanceRatio: Number(v) })} />
            <TextField label="OI Lookback (min)" type="number" min={1} max={120} value={strategy.oiLookbackMinutes ?? 15} onChange={(v) => setStrategy({ ...strategy, oiLookbackMinutes: Number(v) })} />
            <TextField label="Low VIX Threshold" type="number" step="0.5" value={strategy.lowVixThreshold ?? 11} onChange={(v) => setStrategy({ ...strategy, lowVixThreshold: Number(v) })} />
            <TextField label="High VIX Threshold" type="number" step="0.5" value={strategy.highVixThreshold ?? 24} onChange={(v) => setStrategy({ ...strategy, highVixThreshold: Number(v) })} />
            <TextField label="High VIX SL Widen Factor" type="number" step="0.05" value={strategy.highVixStopWidenFactor ?? 1.25} onChange={(v) => setStrategy({ ...strategy, highVixStopWidenFactor: Number(v) })} />
            <TextField label="Min Option OI" type="number" min={0} step="5000" value={strategy.minOptionOpenInterest ?? 50000} onChange={(v) => setStrategy({ ...strategy, minOptionOpenInterest: Number(v) })} />
            <TextField label="Max Bid-Ask Spread (fraction)" type="number" step="0.001" min={0} max={0.5} value={strategy.maxBidAskSpreadPct ?? 0.005} hint="0.005 = 0.5%" onChange={(v) => setStrategy({ ...strategy, maxBidAskSpreadPct: Number(v) })} />
            <ToggleField label="Block Below Low VIX" checked={!!strategy.blockTradesBelowLowVix} onChange={(v) => setStrategy({ ...strategy, blockTradesBelowLowVix: v })} />
          </div>
          <div style={{ display: 'flex', justifyContent: 'flex-end' }}>
            <button className="btn btn-primary" disabled={saving} onClick={() => savePatch('Strategy parameters', { strategy })}>
              <Save size={14} /> Save Strategy Settings
            </button>
          </div>
        </div>
      )}

      {/* 4. DHANHQ & TOKEN */}
      {section === 'dhan' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
          <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))' }}>
            <TextField label="Dhan Client ID" value={dhan.clientId ?? ''} onChange={(v) => setDhan({ ...dhan, clientId: v })} />
            <SecretInput
              label="DhanHQ Access Token"
              hasValue={!!dMeta.hasAccessToken}
              masked={dMeta.accessTokenMasked}
              value={secrets.dhanAccessToken ?? ''}
              cleared={!!clears.dhanAccessToken}
              onChange={(v) => setSecret('dhanAccessToken', v)}
              onToggleClear={() => toggleClear('dhanAccessToken')}
              hint="Masked secret — updates live for REST calls & next WebSocket reconnect."
            />
            <TextField label="REST Base URL" value={dhan.restBaseUrl ?? ''} onChange={(v) => setDhan({ ...dhan, restBaseUrl: v })} />
            <TextField label="Market Feed WS URL" value={dhan.marketFeedWsUrl ?? ''} onChange={(v) => setDhan({ ...dhan, marketFeedWsUrl: v })} />
            <TextField label="Order Update WS URL" value={dhan.orderUpdateWsUrl ?? ''} onChange={(v) => setDhan({ ...dhan, orderUpdateWsUrl: v })} />
            <TextField label="Scrip Master CSV URL" value={dhan.scripMasterCsvUrl ?? ''} onChange={(v) => setDhan({ ...dhan, scripMasterCsvUrl: v })} />
            <TextField label="Order Rate Limit / sec" type="number" min={1} max={100} value={dhan.orderRateLimitPerSecond ?? 10} onChange={(v) => setDhan({ ...dhan, orderRateLimitPerSecond: Number(v) })} />
            <TextField label="Data Rate Limit / sec" type="number" min={1} max={50} value={dhan.dataRateLimitPerSecond ?? 5} onChange={(v) => setDhan({ ...dhan, dataRateLimitPerSecond: Number(v) })} />
            <TextField label="Option Chain Min Interval (ms)" type="number" min={1000} max={60000} value={dhan.optionChainMinIntervalMs ?? 3100} onChange={(v) => setDhan({ ...dhan, optionChainMinIntervalMs: Number(v) })} />
            <TextField label="WS Heartbeat Watchdog (s)" type="number" min={5} max={300} value={dhan.wsHeartbeatWatchdogSeconds ?? 15} onChange={(v) => setDhan({ ...dhan, wsHeartbeatWatchdogSeconds: Number(v) })} />
            <TextField label="HTTP Timeout (s)" type="number" min={3} max={120} value={dhan.httpTimeoutSeconds ?? 10} onChange={(v) => setDhan({ ...dhan, httpTimeoutSeconds: Number(v) })} />
            <TextField label="SL-Limit Buffer (fraction)" type="number" step="0.005" min={0} max={0.2} value={dhan.stopLossLimitBufferPct ?? 0.02} onChange={(v) => setDhan({ ...dhan, stopLossLimitBufferPct: Number(v) })} />
            <ToggleField label="Use SL-Limit on Options" checked={!!dhan.useStopLossLimitOnOptions} onChange={(v) => setDhan({ ...dhan, useStopLossLimitOnOptions: v })} />
          </div>
          <div style={{ display: 'flex', justifyContent: 'flex-end' }}>
            <button
              className="btn btn-primary"
              disabled={saving}
              onClick={() =>
                savePatch(
                  'DhanHQ settings & token',
                  {
                    dhan: {
                      ...dhan,
                      accessToken: secrets.dhanAccessToken || undefined,
                      clearAccessToken: !!clears.dhanAccessToken,
                    },
                  },
                  ['dhanAccessToken']
                )
              }
            >
              <Save size={14} /> Save DhanHQ Settings
            </button>
          </div>
        </div>
      )}

      {/* 5. TELEGRAM & AI */}
      {section === 'telegramAi' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
          <div>
            <h3 style={{ margin: '0 0 8px', fontSize: 12, textTransform: 'uppercase', color: 'var(--text-secondary)' }}>Telegram HITL Bot</h3>
            <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))' }}>
              <SecretInput
                label="Telegram Bot Token"
                hasValue={!!tgMeta.hasBotToken}
                masked={tgMeta.botTokenMasked}
                value={secrets.tgBotToken ?? ''}
                cleared={!!clears.tgBotToken}
                onChange={(v) => setSecret('tgBotToken', v)}
                onToggleClear={() => toggleClear('tgBotToken')}
                hint="Bot client reloads immediately without restart."
              />
              <SecretInput
                label="Webhook Secret Token"
                hasValue={!!tgMeta.hasSecretToken}
                masked={tgMeta.secretTokenMasked}
                value={secrets.tgSecretToken ?? ''}
                cleared={!!clears.tgSecretToken}
                onChange={(v) => setSecret('tgSecretToken', v)}
                onToggleClear={() => toggleClear('tgSecretToken')}
              />
              <TextField label="Owner Chat ID" type="number" value={telegram.ownerChatId ?? 0} onChange={(v) => setTelegram({ ...telegram, ownerChatId: Number(v) })} />
              <div className="kv-item" style={{ display: 'flex', flexDirection: 'column', gap: 5 }}>
                <label className="kv-key">Polling Mode</label>
                <select className="input mono" value={telegram.pollingMode ?? 'Auto'} onChange={(e) => setTelegram({ ...telegram, pollingMode: e.target.value })}>
                  <option value="Auto">Auto</option>
                  <option value="Always">Always</option>
                  <option value="Disabled">Disabled (Webhook only)</option>
                </select>
              </div>
              <TextField label="Webhook Path" value={telegram.webhookPath ?? '/api/telegram/webhook'} onChange={(v) => setTelegram({ ...telegram, webhookPath: v })} />
            </div>
          </div>

          <div>
            <h3 style={{ margin: '0 0 8px', fontSize: 12, textTransform: 'uppercase', color: 'var(--text-secondary)' }}>AI Enrichment Agent</h3>
            <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))' }}>
              <ToggleField label="AI Enrichment Enabled" checked={!!ai.enabled} onChange={(v) => setAi({ ...ai, enabled: v })} />
              <TextField label="AI Provider" value={ai.provider ?? 'OpenAI'} hint="OpenAI, AzureOpenAI, or OpenAI-compatible" onChange={(v) => setAi({ ...ai, provider: v })} />
              <TextField label="Model ID" value={ai.modelId ?? 'gpt-4o-mini'} onChange={(v) => setAi({ ...ai, modelId: v })} />
              <TextField label="Custom Endpoint (optional)" value={ai.endpoint ?? ''} onChange={(v) => setAi({ ...ai, endpoint: v })} />
              <TextField label="Timeout (seconds)" type="number" min={1} max={120} value={ai.timeoutSeconds ?? 5} onChange={(v) => setAi({ ...ai, timeoutSeconds: Number(v) })} />
              <SecretInput
                label="AI API Key"
                hasValue={!!aiMeta.hasApiKey}
                masked={aiMeta.apiKeyMasked}
                value={secrets.aiApiKey ?? ''}
                cleared={!!clears.aiApiKey}
                onChange={(v) => setSecret('aiApiKey', v)}
                onToggleClear={() => toggleClear('aiApiKey')}
                hint="Kernel rebuilds automatically on save."
              />
            </div>
          </div>

          <div style={{ display: 'flex', justifyContent: 'flex-end' }}>
            <button
              className="btn btn-primary"
              disabled={saving}
              onClick={() =>
                savePatch(
                  'Telegram & AI settings',
                  {
                    telegram: {
                      ...telegram,
                      botToken: secrets.tgBotToken || undefined,
                      clearBotToken: !!clears.tgBotToken,
                      secretToken: secrets.tgSecretToken || undefined,
                      clearSecretToken: !!clears.tgSecretToken,
                    },
                    ai: {
                      ...ai,
                      apiKey: secrets.aiApiKey || undefined,
                      clearApiKey: !!clears.aiApiKey,
                    },
                  },
                  ['tgBotToken', 'tgSecretToken', 'aiApiKey']
                )
              }
            >
              <Save size={14} /> Save Telegram &amp; AI Settings
            </button>
          </div>
        </div>
      )}

      {/* 6. NSE MCP & UNIVERSAL ENGINE */}
      {section === 'nseUme' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
          <div>
            <h3 style={{ margin: '0 0 8px', fontSize: 12, textTransform: 'uppercase', color: 'var(--text-secondary)' }}>Official NSE MCP &amp; Bhavcopy</h3>
            <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(240px, 1fr))' }}>
              <ToggleField label="NSE MCP Enabled" checked={!!nseMcp.enabled} onChange={(v) => setNseMcp({ ...nseMcp, enabled: v })} />
              <ToggleField label="Use as Fallback for Dhan" checked={!!nseMcp.useAsFallbackForDhan} onChange={(v) => setNseMcp({ ...nseMcp, useAsFallbackForDhan: v })} />
              <TextField label="Bhavcopy Endpoint" value={nseMcp.bhavcopyEndpoint ?? ''} onChange={(v) => setNseMcp({ ...nseMcp, bhavcopyEndpoint: v })} />
              <TextField label="CM Live Endpoint" value={nseMcp.marketLiveEndpoint ?? ''} onChange={(v) => setNseMcp({ ...nseMcp, marketLiveEndpoint: v })} />
              <TextField label="Timeout (s)" type="number" min={3} max={60} value={nseMcp.timeoutSeconds ?? 15} onChange={(v) => setNseMcp({ ...nseMcp, timeoutSeconds: Number(v) })} />
              <TextField label="Min Request Gap (ms)" type="number" min={0} max={10000} value={nseMcp.minRequestIntervalMs ?? 500} onChange={(v) => setNseMcp({ ...nseMcp, minRequestIntervalMs: Number(v) })} />
              <TextField label="Bhavcopy Sync (IST)" type="time" value={nseMcp.bhavcopySyncTimeIst ?? '17:00'} onChange={(v) => setNseMcp({ ...nseMcp, bhavcopySyncTimeIst: v })} />
              <TextField label="Cache TTL (s)" type="number" min={0} max={3600} value={nseMcp.cacheTtlSeconds ?? 60} onChange={(v) => setNseMcp({ ...nseMcp, cacheTtlSeconds: Number(v) })} />
            </div>
          </div>

          <div>
            <h3 style={{ margin: '0 0 8px', fontSize: 12, textTransform: 'uppercase', color: 'var(--text-secondary)' }}>Universal Market Engine &amp; Provider Keys</h3>
            <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(240px, 1fr))' }}>
              <ToggleField label="Background Schedulers" checked={!!ume.enableBackgroundSchedulers} onChange={(v) => setUme({ ...ume, enableBackgroundSchedulers: v })} />
              <ToggleField label="ECB FX Feed" checked={!!ume.enableEcbFxFeed} onChange={(v) => setUme({ ...ume, enableEcbFxFeed: v })} />
              <ToggleField label="Telegram Scanner Alerts" checked={!!ume.notifyTelegramOnScannerSignals} onChange={(v) => setUme({ ...ume, notifyTelegramOnScannerSignals: v })} />
              <TextField label="Live Scanner Interval (s)" type="number" min={30} max={3600} value={ume.liveScannerIntervalSeconds ?? 120} onChange={(v) => setUme({ ...ume, liveScannerIntervalSeconds: Number(v) })} />
              <TextField label="News Poll Interval (s)" type="number" min={60} max={7200} value={ume.newsPollIntervalSeconds ?? 600} onChange={(v) => setUme({ ...ume, newsPollIntervalSeconds: Number(v) })} />
              <TextField label="Macro Poll Interval (s)" type="number" min={60} max={7200} value={ume.macroPollIntervalSeconds ?? 900} onChange={(v) => setUme({ ...ume, macroPollIntervalSeconds: Number(v) })} />
              <TextField label="Provider Health Interval (s)" type="number" min={15} max={3600} value={ume.providerHealthIntervalSeconds ?? 60} onChange={(v) => setUme({ ...ume, providerHealthIntervalSeconds: Number(v) })} />
              <TextField label="Scanner Alert Cooldown (s)" type="number" min={10} max={3600} value={ume.scannerTelegramCooldownSeconds ?? 300} onChange={(v) => setUme({ ...ume, scannerTelegramCooldownSeconds: Number(v) })} />
              <TextField label="News API Base URL" value={ume.newsApiBaseUrl ?? ''} onChange={(v) => setUme({ ...ume, newsApiBaseUrl: v })} />
              <SecretInput label="News API Key" hasValue={!!uMeta.hasNewsApiKey} masked={uMeta.newsApiKeyMasked} value={secrets.newsApiKey ?? ''} cleared={!!clears.newsApiKey} onChange={(v) => setSecret('newsApiKey', v)} onToggleClear={() => toggleClear('newsApiKey')} />
              <SecretInput label="FRED API Key" hasValue={!!uMeta.hasFredApiKey} masked={uMeta.fredApiKeyMasked} value={secrets.fredApiKey ?? ''} cleared={!!clears.fredApiKey} onChange={(v) => setSecret('fredApiKey', v)} onToggleClear={() => toggleClear('fredApiKey')} />
              <SecretInput label="AlphaVantage API Key" hasValue={!!uMeta.hasAlphaVantageApiKey} masked={uMeta.alphaVantageApiKeyMasked} value={secrets.alphaVantageApiKey ?? ''} cleared={!!clears.alphaVantageApiKey} onChange={(v) => setSecret('alphaVantageApiKey', v)} onToggleClear={() => toggleClear('alphaVantageApiKey')} />
              <SecretInput label="TwelveData API Key" hasValue={!!uMeta.hasTwelveDataApiKey} masked={uMeta.twelveDataApiKeyMasked} value={secrets.twelveDataApiKey ?? ''} cleared={!!clears.twelveDataApiKey} onChange={(v) => setSecret('twelveDataApiKey', v)} onToggleClear={() => toggleClear('twelveDataApiKey')} />
            </div>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 10, marginTop: 10 }}>
              <TextField label="Default Equity Universe (comma-separated)" value={ume.defaultEquityUniverse ?? ''} onChange={(v) => setUme({ ...ume, defaultEquityUniverse: v })} />
              <TextField label="Official RSS Feeds (comma-separated URLs)" value={ume.rssFeeds ?? ''} onChange={(v) => setUme({ ...ume, rssFeeds: v })} />
            </div>
          </div>

          <div style={{ display: 'flex', justifyContent: 'flex-end' }}>
            <button
              className="btn btn-primary"
              disabled={saving}
              onClick={() =>
                savePatch(
                  'NSE MCP & Universal Engine settings',
                  {
                    nseMcp,
                    universalEngine: {
                      ...ume,
                      defaultEquityUniverse: csvToArr(ume.defaultEquityUniverse ?? ''),
                      rssFeeds: csvToArr(ume.rssFeeds ?? ''),
                      newsApiKey: secrets.newsApiKey || undefined,
                      clearNewsApiKey: !!clears.newsApiKey,
                      fredApiKey: secrets.fredApiKey || undefined,
                      clearFredApiKey: !!clears.fredApiKey,
                      alphaVantageApiKey: secrets.alphaVantageApiKey || undefined,
                      clearAlphaVantageApiKey: !!clears.alphaVantageApiKey,
                      twelveDataApiKey: secrets.twelveDataApiKey || undefined,
                      clearTwelveDataApiKey: !!clears.twelveDataApiKey,
                    },
                  },
                  ['newsApiKey', 'fredApiKey', 'alphaVantageApiKey', 'twelveDataApiKey']
                )
              }
            >
              <Save size={14} /> Save NSE MCP &amp; Feeds
            </button>
          </div>
        </div>
      )}

      {/* 7. DASHBOARD & INFRA */}
      {section === 'dashboardInfra' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
          <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))' }}>
            <SecretInput
              label="Dashboard Auth Token"
              hasValue={!!dbMeta.hasAuthToken}
              masked={dbMeta.authTokenMasked}
              value={secrets.dashboardAuthToken ?? ''}
              cleared={!!clears.dashboardAuthToken}
              onChange={(v) => setSecret('dashboardAuthToken', v)}
              onToggleClear={() => toggleClear('dashboardAuthToken')}
              hint="If set, you'll need the new token to sign in again."
            />
            <ToggleField label="Require Auth for Reads" checked={!!dashboard.requireAuthForReads} onChange={(v) => setDashboard({ ...dashboard, requireAuthForReads: v })} />
            <TextField label="SSE Stream Interval (s)" type="number" min={1} max={30} value={dashboard.streamIntervalSeconds ?? 2} onChange={(v) => setDashboard({ ...dashboard, streamIntervalSeconds: Number(v) })} />
            <ToggleField label="Auto-Migrate Database" checked={!!infra.autoMigrateDatabase} onChange={(v) => setInfra({ ...infra, autoMigrateDatabase: v })} />
            <TextField label="Proposal Sweeper Interval (s)" type="number" min={5} max={600} value={infra.proposalSweeperIntervalSeconds ?? 15} onChange={(v) => setInfra({ ...infra, proposalSweeperIntervalSeconds: Number(v) })} />
            <TextField label="PostgreSQL Connection (read-only, password masked)" disabled value={toStr(infMeta.postgresConnectionMasked)} hint="Restart required to change DB host/connection." onChange={() => {}} />
            <TextField label="Redis Connection (read-only, password masked)" disabled value={toStr(infMeta.redisConnectionMasked)} hint="Restart required to change Redis host/connection." onChange={() => {}} />
          </div>
          <div style={{ display: 'flex', justifyContent: 'flex-end' }}>
            <button
              className="btn btn-primary"
              disabled={saving}
              onClick={() =>
                savePatch(
                  'Dashboard & Infrastructure settings',
                  {
                    dashboard: {
                      ...dashboard,
                      authToken: secrets.dashboardAuthToken || undefined,
                      clearAuthToken: !!clears.dashboardAuthToken,
                    },
                    infrastructure: infra,
                  },
                  ['dashboardAuthToken']
                )
              }
            >
              <Save size={14} /> Save Dashboard &amp; Infra Settings
            </button>
          </div>
        </div>
      )}
    </div>
  );
};
