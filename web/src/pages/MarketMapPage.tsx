import React, { useEffect, useMemo, useState } from 'react';
import {
  AlertTriangle,
  FolderPlus,
  LayoutGrid,
  Pencil,
  Plus,
  RefreshCw,
  Search,
  Settings2,
  Trash2,
  TrendingDown,
  TrendingUp,
  X,
} from 'lucide-react';
import { Line, LineChart, ResponsiveContainer, Tooltip, YAxis } from 'recharts';
import { api } from '../lib/api';
import { formatPrice } from '../lib/format';
import { ExpandableCard } from '../components/ExpandableCard';
import { TimestampBadge } from '../components/Infographics';
import { UnderlyingScoreBars } from '../components/UnderlyingScoreBars';
import { useUnderlyingScores } from '../hooks/useUnderlyingScores';

export interface MarketMapBasketOption {
  id: string;
  label: string;
  basketId?: string;
  watchlistId?: string;
  count: number;
  kind?: 'predefined' | 'user' | 'watchlist';
}

export interface MarketMapSparkPoint {
  t: string;
  p: number;
}

export interface MarketMapStockItem {
  symbol: string;
  securityId: string;
  ltp: number | null;
  open: number | null;
  high: number | null;
  low: number | null;
  previousClose: number | null;
  change: number | null;
  changePct: number | null;
  volume: number | null;
  provider: string;
  quality: string;
  retrievedAtUtc: string;
  sparkline: MarketMapSparkPoint[];
}

export interface MarketMapErrorItem {
  source: string;
  message: string;
  exceptionType?: string;
}

export interface MarketMapResponse {
  basket: string;
  basketId?: string | null;
  watchlistId?: string | null;
  baskets: MarketMapBasketOption[];
  items: MarketMapStockItem[];
  count: number;
  errors?: MarketMapErrorItem[];
  error?: string | null;
  generatedAtUtc: string;
}

export interface UserBasketItem {
  itemId: string;
  basketId: string;
  symbol: string;
  securityId: string;
  exchangeSegment: string;
  displayName: string;
  addedAtUtc: string;
}

export interface UserBasket {
  basketId: string;
  name: string;
  description: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  items: UserBasketItem[];
}

export interface PredefinedBasket {
  id: string;
  name: string;
  description: string;
  symbols: string[];
}

export interface SymbolSuggestion {
  symbol: string;
  tradingSymbol: string;
  displayName: string;
  securityId: string;
  exchangeSegment: string;
  lotSize: number;
}

interface Props {
  data?: MarketMapResponse;
  error?: unknown;
  liveQuotes?: Record<string, { ltp: number; utc: string }>;
  selectedBasket: string;
  onSelectBasket: (basket: string) => void;
  onRefresh: () => void;
  onToast?: (kind: 'ok' | 'err', text: string) => void;
  isFetching: boolean;
  nowMs: number;
}

export const MarketMapPage: React.FC<Props> = ({
  data,
  error,
  liveQuotes,
  selectedBasket,
  onSelectBasket,
  onRefresh,
  onToast,
  isFetching,
  nowMs,
}) => {
  const [search, setSearch] = useState('');
  const [sortBy, setSortBy] = useState<'pctDesc' | 'pctAsc' | 'symbol'>('pctDesc');
  const [showManage, setShowManage] = useState(false);

  // Basket management state
  const [predefinedBaskets, setPredefinedBaskets] = useState<PredefinedBasket[]>([]);
  const [userBaskets, setUserBaskets] = useState<UserBasket[]>([]);
  const [activeEditBasketId, setActiveEditBasketId] = useState<string>('');
  const [newBasketName, setNewBasketName] = useState('');
  const [newBasketDesc, setNewBasketDesc] = useState('');
  const [editingName, setEditingName] = useState('');
  const [busyBasket, setBusyBasket] = useState(false);
  const [basketError, setBasketError] = useState<string | null>(null);

  // Symbol autosuggestion state
  const [symbolQuery, setSymbolQuery] = useState('');
  const [suggestions, setSuggestions] = useState<SymbolSuggestion[]>([]);
  const [searchingSymbols, setSearchingSymbols] = useState(false);
  const [showSuggestions, setShowSuggestions] = useState(false);

  const loadBaskets = async () => {
    try {
      const res = await api.get<{ predefined: PredefinedBasket[]; userBaskets: UserBasket[]; error?: string | null }>('/api/v1/market/baskets');
      setPredefinedBaskets(res.predefined ?? []);
      setUserBaskets(res.userBaskets ?? []);
      setBasketError(res.error ?? null);
      if (!activeEditBasketId && res.userBaskets?.length) {
        setActiveEditBasketId(res.userBaskets[0].basketId);
        setEditingName(res.userBaskets[0].name);
      }
    } catch (err) {
      setBasketError(err instanceof Error ? err.message : 'Failed to load baskets');
    }
  };

  useEffect(() => {
    loadBaskets();
  }, []);

  useEffect(() => {
    if (showManage) {
      loadBaskets();
    }
  }, [showManage]);

  const handleClonePredefined = async (pb: PredefinedBasket) => {
    setBusyBasket(true);
    try {
      const created = await api.post<{ basket: UserBasket }>('/api/v1/market/baskets', {
        name: `${pb.name} (Custom)`,
        description: `Cloned from ${pb.name}`,
      });
      await Promise.all(
        pb.symbols.map((sym) =>
          api.post(`/api/v1/market/baskets/${created.basket.basketId}/items`, { symbol: sym }).catch(() => null)
        )
      );
      await loadBaskets();
      setActiveEditBasketId(created.basket.basketId);
      setEditingName(created.basket.name);
      onSelectBasket(`BASKET:${created.basket.basketId}`);
      onRefresh();
      onToast?.('ok', `Cloned ${pb.name} into "${created.basket.name}" — you can now add or remove stocks.`);
    } catch (err) {
      onToast?.('err', err instanceof Error ? err.message : 'Failed to clone basket');
    } finally {
      setBusyBasket(false);
    }
  };

  // If user selected a user basket in dropdown, sync activeEditBasketId
  useEffect(() => {
    if (selectedBasket.startsWith('BASKET:')) {
      const id = selectedBasket.slice('BASKET:'.length);
      setActiveEditBasketId(id);
      const found = userBaskets.find((b) => b.basketId === id);
      if (found) setEditingName(found.name);
    }
  }, [selectedBasket, userBaskets]);

  // Debounced symbol search as user types
  useEffect(() => {
    if (!showManage) return;
    const handle = setTimeout(async () => {
      setSearchingSymbols(true);
      try {
        const res = await api.get<{ items: SymbolSuggestion[] }>(
          `/api/v1/market/symbols/search?q=${encodeURIComponent(symbolQuery.trim())}&limit=12`
        );
        setSuggestions(res.items ?? []);
      } catch (err) {
        setSuggestions([]);
        setBasketError(err instanceof Error ? err.message : 'Symbol search failed');
      } finally {
        setSearchingSymbols(false);
      }
    }, 180);
    return () => clearTimeout(handle);
  }, [symbolQuery, showManage]);

  const handleCreateBasket = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!newBasketName.trim()) return;
    setBusyBasket(true);
    try {
      const res = await api.post<{ basket: UserBasket }>('/api/v1/market/baskets', {
        name: newBasketName.trim(),
        description: newBasketDesc.trim(),
      });
      setNewBasketName('');
      setNewBasketDesc('');
      await loadBaskets();
      setActiveEditBasketId(res.basket.basketId);
      setEditingName(res.basket.name);
      onSelectBasket(`BASKET:${res.basket.basketId}`);
      onRefresh();
      onToast?.('ok', `Created basket "${res.basket.name}".`);
    } catch (err) {
      onToast?.('err', err instanceof Error ? err.message : 'Failed to create basket');
    } finally {
      setBusyBasket(false);
    }
  };

  const handleRenameBasket = async () => {
    if (!activeEditBasketId || !editingName.trim()) return;
    setBusyBasket(true);
    try {
      await api.put(`/api/v1/market/baskets/${activeEditBasketId}`, {
        name: editingName.trim(),
        description: '',
      });
      await loadBaskets();
      onRefresh();
      onToast?.('ok', `Renamed basket to "${editingName.trim()}".`);
    } catch (err) {
      onToast?.('err', err instanceof Error ? err.message : 'Rename failed');
    } finally {
      setBusyBasket(false);
    }
  };

  const handleDeleteBasket = async (basketId: string) => {
    setBusyBasket(true);
    try {
      await api.del(`/api/v1/market/baskets/${basketId}`);
      if (selectedBasket === `BASKET:${basketId}`) {
        onSelectBasket('NIFTY50');
      }
      if (activeEditBasketId === basketId) {
        setActiveEditBasketId('');
      }
      await loadBaskets();
      onRefresh();
      onToast?.('ok', 'Deleted basket.');
    } catch (err) {
      onToast?.('err', err instanceof Error ? err.message : 'Delete failed');
    } finally {
      setBusyBasket(false);
    }
  };

  const handleAddSymbol = async (suggestion: SymbolSuggestion) => {
    if (!activeEditBasketId) {
      onToast?.('err', 'Create or select a user basket first.');
      return;
    }
    setBusyBasket(true);
    try {
      await api.post(`/api/v1/market/baskets/${activeEditBasketId}/items`, {
        symbol: suggestion.symbol,
        securityId: suggestion.securityId,
        exchangeSegment: suggestion.exchangeSegment,
        displayName: suggestion.displayName,
      });
      setSymbolQuery('');
      setShowSuggestions(false);
      await loadBaskets();
      onSelectBasket(`BASKET:${activeEditBasketId}`);
      onRefresh();
      onToast?.('ok', `Added ${suggestion.symbol} (${suggestion.securityId}) to basket.`);
    } catch (err) {
      onToast?.('err', err instanceof Error ? err.message : 'Failed to add symbol');
    } finally {
      setBusyBasket(false);
    }
  };

  const handleRemoveSymbol = async (basketId: string, itemId: string) => {
    setBusyBasket(true);
    try {
      await api.del(`/api/v1/market/baskets/${basketId}/items/${itemId}`);
      await loadBaskets();
      onRefresh();
    } catch (err) {
      onToast?.('err', err instanceof Error ? err.message : 'Failed to remove symbol');
    } finally {
      setBusyBasket(false);
    }
  };

  const baskets = data?.baskets ?? [
    { id: 'NIFTY50', label: 'NIFTY 50 (Predefined)', count: 50 },
    { id: 'BANKNIFTY', label: 'BANK NIFTY (Predefined)', count: 12 },
    { id: 'NIFTYIT', label: 'NIFTY IT (Predefined)', count: 10 },
    { id: 'STOCK_BASKET', label: 'Configured Stock Basket', count: 0 },
  ];

  // Merge real-time SignalR QuoteUpdated ticks onto polled market map items
  const liveMergedItems = useMemo(() => {
    return (data?.items ?? []).map((item) => {
      const liveTick = liveQuotes?.[item.securityId];
      if (!liveTick || liveTick.ltp <= 0) return item;

      const ltp = liveTick.ltp;
      const prevClose = item.previousClose ?? item.open ?? ltp;
      const high = item.high !== null ? Math.max(item.high, ltp) : ltp;
      const low = item.low !== null ? Math.min(item.low, ltp) : ltp;
      const change = prevClose > 0 ? Number((ltp - prevClose).toFixed(2)) : item.change;
      const changePct = prevClose > 0 ? Number((((ltp - prevClose) / prevClose) * 100).toFixed(2)) : item.changePct;
      const sparkline = item.sparkline.length
        ? [...item.sparkline.slice(0, -1), { t: liveTick.utc, p: ltp }]
        : [{ t: liveTick.utc, p: ltp }];

      return {
        ...item,
        ltp,
        high,
        low,
        change,
        changePct,
        provider: item.provider.includes('DhanHQ') ? item.provider : 'DhanHQ (Live)',
        quality: 'Valid',
        retrievedAtUtc: liveTick.utc,
        sparkline,
      };
    });
  }, [data?.items, liveQuotes]);

  const filteredItems = useMemo(() => {
    const q = search.trim().toUpperCase();
    const list = liveMergedItems.filter((it) => !q || it.symbol.toUpperCase().includes(q));
    return [...list].sort((a, b) => {
      if (sortBy === 'symbol') return a.symbol.localeCompare(b.symbol);
      const ap = a.changePct ?? -9999;
      const bp = b.changePct ?? -9999;
      return sortBy === 'pctDesc' ? bp - ap : ap - bp;
    });
  }, [liveMergedItems, search, sortBy]);

  const { getScore } = useUnderlyingScores(filteredItems.map((s) => s.symbol));

  const gainers = liveMergedItems.filter((i) => (i.changePct ?? 0) > 0).length;
  const losers = liveMergedItems.filter((i) => (i.changePct ?? 0) < 0).length;
  const liveCount = liveMergedItems.filter((i) => i.quality === 'Valid').length;
  const editingBasket = userBaskets.find((b) => b.basketId === activeEditBasketId);

  const mapErrors: Array<{ source: string; message: string }> = [];
  if (error) {
    mapErrors.push({ source: 'Market Map API', message: error instanceof Error ? error.message : String(error) });
  }
  if (basketError) {
    mapErrors.push({ source: 'Baskets', message: basketError });
  }
  for (const be of data?.errors ?? []) {
    mapErrors.push({ source: be.source, message: be.exceptionType ? `[${be.exceptionType}] ${be.message}` : be.message });
  }

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      {mapErrors.length > 0 && (
        <div
          className="card"
          style={{
            borderColor: 'rgba(239, 68, 68, 0.5)',
            background: 'rgba(239, 68, 68, 0.08)',
            display: 'flex',
            flexDirection: 'column',
            gap: 6,
          }}
        >
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, color: '#f87171', fontWeight: 600, fontSize: 13 }}>
            <AlertTriangle size={15} /> Market Map Errors &amp; Diagnostics ({mapErrors.length})
          </div>
          {mapErrors.slice(0, 12).map((e, idx) => (
            <div key={idx} className="mono" style={{ fontSize: 12, color: 'var(--text-primary)', wordBreak: 'break-word' }}>
              <strong>{e.source}:</strong> {e.message}
            </div>
          ))}
          {mapErrors.length > 12 && (
            <div className="muted" style={{ fontSize: 11 }}>…and {mapErrors.length - 12} more error(s).</div>
          )}
        </div>
      )}
      {showManage && (
        <div className="card" style={{ borderColor: 'rgba(56, 189, 248, 0.35)' }}>
          <div className="card-header">
            <div>
              <h2 className="card-title">
                <Settings2 size={14} className="accent" /> Basket Management &amp; Symbol Autosuggestion
              </h2>
              <div className="card-subtitle">
                Switch predefined baskets or create &amp; customize user-defined baskets with instant symbol resolution
              </div>
            </div>
            <button type="button" className="btn btn-sm" onClick={() => setShowManage(false)}>
              <X size={13} /> Close
            </button>
          </div>

          <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(290px, 1fr))', gap: 14 }}>
            {/* Predefined Baskets */}
            <div className="kv-item" style={{ padding: 12 }}>
              <div className="kv-key" style={{ marginBottom: 8 }}>Predefined Baskets</div>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                {predefinedBaskets.map((pb) => (
                  <div
                    key={pb.id}
                    style={{
                      display: 'flex',
                      justifyContent: 'space-between',
                      alignItems: 'center',
                      padding: '6px 8px',
                      borderRadius: 6,
                      background: selectedBasket === pb.id ? 'rgba(56,189,248,0.12)' : 'rgba(255,255,255,0.03)',
                      border: selectedBasket === pb.id ? '1px solid rgba(56,189,248,0.4)' : '1px solid var(--border-subtle)',
                    }}
                  >
                    <div>
                      <strong style={{ fontSize: 12.5 }}>{pb.name}</strong>
                      <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>
                        {pb.symbols.length} symbols · {pb.description}
                      </div>
                    </div>
                    <div style={{ display: 'flex', gap: 6 }}>
                      <button type="button" className="btn btn-sm" onClick={() => onSelectBasket(pb.id)}>
                        View
                      </button>
                      <button
                        type="button"
                        className="btn btn-sm"
                        disabled={busyBasket}
                        onClick={() => handleClonePredefined(pb)}
                        title="Clone into a customizable user basket so you can add/remove stocks"
                      >
                        <Plus size={11} /> Customize
                      </button>
                    </div>
                  </div>
                ))}
              </div>
            </div>

            {/* Create & Manage User Baskets */}
            <div className="kv-item" style={{ padding: 12, display: 'flex', flexDirection: 'column', gap: 10 }}>
              <div className="kv-key">User-Defined Baskets</div>
              <form onSubmit={handleCreateBasket} style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
                <input
                  className="input"
                  placeholder="New basket name (e.g. Momentum)"
                  value={newBasketName}
                  onChange={(e) => setNewBasketName(e.target.value)}
                  style={{ flex: '1 1 160px' }}
                />
                <input
                  className="input"
                  placeholder="Description (optional)"
                  value={newBasketDesc}
                  onChange={(e) => setNewBasketDesc(e.target.value)}
                  style={{ flex: '1 1 130px' }}
                />
                <button type="submit" className="btn btn-primary btn-sm" disabled={busyBasket || !newBasketName.trim()}>
                  <FolderPlus size={12} /> Create
                </button>
              </form>

              {userBaskets.length === 0 ? (
                <div className="muted" style={{ fontSize: 12 }}>No user-defined baskets yet. Create one above to add symbols.</div>
              ) : (
                <>
                  <div style={{ display: 'flex', gap: 6, alignItems: 'center', flexWrap: 'wrap' }}>
                    <select
                      className="input"
                      value={activeEditBasketId}
                      onChange={(e) => {
                        setActiveEditBasketId(e.target.value);
                        const found = userBaskets.find((b) => b.basketId === e.target.value);
                        if (found) setEditingName(found.name);
                      }}
                      style={{ flex: '1 1 160px' }}
                    >
                      {userBaskets.map((b) => (
                        <option key={b.basketId} value={b.basketId}>
                          {b.name} ({b.items.length})
                        </option>
                      ))}
                    </select>
                    <input
                      className="input"
                      value={editingName}
                      onChange={(e) => setEditingName(e.target.value)}
                      placeholder="Rename basket..."
                      style={{ width: 135 }}
                    />
                    <button
                      type="button"
                      className="btn btn-sm"
                      disabled={busyBasket || !editingName.trim() || !activeEditBasketId}
                      onClick={handleRenameBasket}
                      title="Rename basket"
                    >
                      <Pencil size={12} />
                    </button>
                    <button
                      type="button"
                      className="btn btn-sm btn-red"
                      disabled={busyBasket || !activeEditBasketId}
                      onClick={() => activeEditBasketId && handleDeleteBasket(activeEditBasketId)}
                      title="Delete basket"
                    >
                      <Trash2 size={12} />
                    </button>
                  </div>

                  {/* Symbol Search with Autosuggestion */}
                  {editingBasket && (
                    <div style={{ position: 'relative' }}>
                      <div style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                        <div style={{ position: 'relative', flex: 1 }}>
                          <Search size={13} style={{ position: 'absolute', left: 9, top: '50%', transform: 'translateY(-50%)', color: 'var(--text-muted)' }} />
                          <input
                            className="input"
                            style={{ width: '100%', paddingLeft: 28 }}
                            placeholder="Type symbol to search & auto-resolve (e.g. RELIANCE, SBIN, TCS)..."
                            value={symbolQuery}
                            onFocus={() => setShowSuggestions(true)}
                            onChange={(e) => {
                              setSymbolQuery(e.target.value);
                              setShowSuggestions(true);
                            }}
                            onKeyDown={(e) => {
                              if (e.key === 'Enter' && suggestions.length > 0) {
                                e.preventDefault();
                                handleAddSymbol(suggestions[0]);
                              } else if (e.key === 'Escape') {
                                setShowSuggestions(false);
                              }
                            }}
                          />
                        </div>
                        {suggestions.length > 0 && symbolQuery.trim() && (
                          <button
                            type="button"
                            className="btn btn-primary btn-sm"
                            disabled={busyBasket}
                            onClick={() => handleAddSymbol(suggestions[0])}
                          >
                            <Plus size={12} /> Add {suggestions[0].symbol}
                          </button>
                        )}
                      </div>

                      {showSuggestions && (
                        <div
                          style={{
                            position: 'absolute',
                            top: '100%',
                            left: 0,
                            right: 0,
                            zIndex: 40,
                            marginTop: 4,
                            background: '#0f172a',
                            border: '1px solid rgba(56, 189, 248, 0.4)',
                            borderRadius: 8,
                            maxHeight: 220,
                            overflowY: 'auto',
                            boxShadow: '0 10px 30px rgba(0,0,0,0.55)',
                          }}
                        >
                          <div style={{ display: 'flex', justifyContent: 'space-between', padding: '5px 10px', fontSize: 10.5, color: 'var(--text-muted)', borderBottom: '1px solid rgba(255,255,255,0.08)' }}>
                            <span>{searchingSymbols ? 'Searching instruments…' : `${suggestions.length} resolved match(es)`}</span>
                            <button type="button" onClick={() => setShowSuggestions(false)} style={{ background: 'none', border: 'none', color: 'var(--text-muted)', cursor: 'pointer' }}>
                              Close
                            </button>
                          </div>
                          {suggestions.map((s) => (
                            <button
                              key={`${s.symbol}-${s.securityId}`}
                              type="button"
                              onClick={() => handleAddSymbol(s)}
                              style={{
                                width: '100%',
                                textAlign: 'left',
                                background: 'transparent',
                                border: 'none',
                                borderBottom: '1px solid rgba(255,255,255,0.05)',
                                padding: '7px 10px',
                                cursor: 'pointer',
                                display: 'flex',
                                justifyContent: 'space-between',
                                alignItems: 'center',
                                color: 'var(--text-primary)',
                              }}
                            >
                              <div>
                                <strong className="mono" style={{ fontSize: 12.5 }}>{s.symbol}</strong>{' '}
                                <span style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>{s.displayName !== s.symbol ? s.displayName : ''}</span>
                              </div>
                              <div style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                                <span className="badge blue" style={{ fontSize: 10 }}>{s.exchangeSegment}</span>
                                <span className="mono" style={{ fontSize: 10.5, color: 'var(--text-muted)' }}>ID: {s.securityId}</span>
                              </div>
                            </button>
                          ))}
                          {!searchingSymbols && suggestions.length === 0 && (
                            <div style={{ padding: 10, fontSize: 12, color: 'var(--text-muted)' }}>No matching symbols found.</div>
                          )}
                        </div>
                      )}

                      {/* Current Basket Symbols */}
                      <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, marginTop: 10 }}>
                        {editingBasket.items.length === 0 ? (
                          <span className="muted" style={{ fontSize: 11.5 }}>Basket is empty — search and select symbols above.</span>
                        ) : (
                          editingBasket.items.map((it) => (
                            <span
                              key={it.itemId}
                              className="badge"
                              style={{ display: 'inline-flex', alignItems: 'center', gap: 5, padding: '4px 8px' }}
                            >
                              <strong className="mono">{it.symbol}</strong>
                              <button
                                type="button"
                                onClick={() => handleRemoveSymbol(editingBasket.basketId, it.itemId)}
                                style={{ background: 'none', border: 'none', color: 'var(--text-muted)', cursor: 'pointer', padding: 0, display: 'inline-flex' }}
                                title={`Remove ${it.symbol}`}
                              >
                                <X size={11} />
                              </button>
                            </span>
                          ))
                        )}
                      </div>
                    </div>
                  )}
                </>
              )}
            </div>
          </div>
        </div>
      )}

      <ExpandableCard
        title={
          <>
            <LayoutGrid size={14} className="accent" /> Market Map — Live Basket Heatmap &amp; Cards
          </>
        }
        subtitle="Real-time DhanHQ WebSocket + NSE MCP quotes, day range &amp; price trend per stock"
        actions={
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
            <select
              className="input"
              value={selectedBasket}
              onChange={(e) => onSelectBasket(e.target.value)}
              style={{ minWidth: 210 }}
              aria-label="Select Basket"
            >
              {baskets.map((b) => (
                <option key={b.id} value={b.id}>
                  {b.label} ({b.count})
                </option>
              ))}
            </select>
            <button
              type="button"
              className={`btn btn-sm ${showManage ? 'btn-primary' : ''}`}
              onClick={() => setShowManage((v) => !v)}
              title="Create/edit baskets & search symbols"
            >
              <Settings2 size={12} /> Manage Baskets
            </button>
            <button
              type="button"
              className="btn btn-sm"
              onClick={onRefresh}
              disabled={isFetching}
              title="Refresh quotes now"
            >
              <RefreshCw size={12} className={isFetching ? 'spin' : undefined} /> Refresh
            </button>
            <TimestampBadge
              utc={
                liveMergedItems.reduce((latest, it) => {
                  const t = it.retrievedAtUtc;
                  return !latest || (t && t > latest) ? t : latest;
                }, data?.generatedAtUtc ?? '') || data?.generatedAtUtc
              }
              nowMs={nowMs}
            />
          </div>
        }
      >
        {(isFullscreen) => (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            {/* Summary & Filter Bar */}
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, alignItems: 'center', justifyContent: 'space-between' }}>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, alignItems: 'center' }}>
                <span className="badge">{filteredItems.length} / {data?.count ?? 0} Stocks</span>
                <span className="badge green"><TrendingUp size={11} /> Gainers: {gainers}</span>
                <span className="badge red"><TrendingDown size={11} /> Losers: {losers}</span>
                <span className="badge blue">Live/Valid: {liveCount}</span>
              </div>
              <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
                <div style={{ position: 'relative' }}>
                  <Search size={13} style={{ position: 'absolute', left: 9, top: '50%', transform: 'translateY(-50%)', color: 'var(--text-muted)' }} />
                  <input
                    className="input"
                    value={search}
                    onChange={(e) => setSearch(e.target.value)}
                    placeholder="Filter symbol..."
                    style={{ paddingLeft: 28, width: 165 }}
                  />
                </div>
                <select className="input" value={sortBy} onChange={(e) => setSortBy(e.target.value as any)}>
                  <option value="pctDesc">% Change ↓</option>
                  <option value="pctAsc">% Change ↑</option>
                  <option value="symbol">Symbol A–Z</option>
                </select>
              </div>
            </div>

            {!filteredItems.length ? (
              <div className="empty-state">
                No stocks found in this basket. Click <strong>Manage Baskets</strong> to add symbols with autosuggestion or select a predefined basket above.
              </div>
            ) : (
              <div
                style={{
                  display: 'grid',
                  gridTemplateColumns: isFullscreen
                    ? 'repeat(auto-fill, minmax(225px, 1fr))'
                    : 'repeat(auto-fill, minmax(205px, 1fr))',
                  gap: 10,
                }}
              >
                {filteredItems.map((stock) => {
                  const pct = stock.changePct ?? 0;
                  const chg = stock.change ?? 0;
                  const isPos = pct > 0 || (pct === 0 && chg > 0);
                  const isNeg = pct < 0 || (pct === 0 && chg < 0);
                  const accent = isPos ? '#22c55e' : isNeg ? '#ef4444' : '#94a3b8';
                  const bgTint = isPos
                    ? 'rgba(34, 197, 94, 0.08)'
                    : isNeg
                    ? 'rgba(239, 68, 68, 0.08)'
                    : 'rgba(148, 163, 184, 0.05)';
                  const borderTint = isPos
                    ? 'rgba(34, 197, 94, 0.35)'
                    : isNeg
                    ? 'rgba(239, 68, 68, 0.35)'
                    : 'var(--border-subtle)';

                  const low = stock.low ?? stock.ltp ?? 0;
                  const high = stock.high ?? stock.ltp ?? 0;
                  const ltp = stock.ltp ?? 0;
                  const rangeSpan = high - low;
                  const rangePct = rangeSpan > 0 && ltp > 0 ? Math.max(0, Math.min(100, ((ltp - low) / rangeSpan) * 100)) : 50;

                  const spark = stock.sparkline.map((pt, idx) => ({ idx, p: pt.p }));
                  const prices = spark.map((s) => s.p);
                  const minP = prices.length ? Math.min(...prices) : 0;
                  const maxP = prices.length ? Math.max(...prices) : 0;

                  const activeUserBasket = selectedBasket.startsWith('BASKET:')
                    ? userBaskets.find((b) => b.basketId === selectedBasket.slice('BASKET:'.length))
                    : undefined;
                  const matchingBasketItem = activeUserBasket?.items.find(
                    (it) => it.symbol.toUpperCase() === stock.symbol.toUpperCase()
                  );

                  return (
                    <div
                      key={stock.symbol}
                      style={{
                        background: bgTint,
                        border: `1px solid ${borderTint}`,
                        borderRadius: 10,
                        padding: '10px 12px',
                        display: 'flex',
                        flexDirection: 'column',
                        gap: 6,
                        transition: 'transform 0.15s ease, border-color 0.15s ease',
                      }}
                    >
                      {/* Header: Symbol & % Change */}
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 6 }}>
                        <strong className="mono" style={{ fontSize: 13.5, color: 'var(--text-primary)' }}>
                          {stock.symbol}
                        </strong>
                        <div style={{ display: 'flex', alignItems: 'center', gap: 4 }}>
                          <span
                            className="mono"
                            style={{
                              fontSize: 11.5,
                              fontWeight: 700,
                              color: accent,
                              background: isPos ? 'rgba(34,197,94,0.14)' : isNeg ? 'rgba(239,68,68,0.14)' : 'rgba(148,163,184,0.12)',
                              padding: '2px 6px',
                              borderRadius: 5,
                            }}
                          >
                            {stock.changePct !== null ? `${pct >= 0 ? '+' : ''}${pct.toFixed(2)}%` : '—'}
                          </span>
                          {activeUserBasket && matchingBasketItem && (
                            <button
                              type="button"
                              onClick={() => handleRemoveSymbol(activeUserBasket.basketId, matchingBasketItem.itemId)}
                              disabled={busyBasket}
                              title={`Remove ${stock.symbol} from ${activeUserBasket.name}`}
                              style={{
                                background: 'rgba(255,255,255,0.06)',
                                border: '1px solid rgba(255,255,255,0.12)',
                                borderRadius: 4,
                                color: 'var(--text-muted)',
                                cursor: 'pointer',
                                padding: 2,
                                display: 'inline-flex',
                              }}
                            >
                              <X size={11} />
                            </button>
                          )}
                        </div>
                      </div>

                      {/* Price & Change */}
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'baseline' }}>
                        <span className="mono" style={{ fontSize: 16, fontWeight: 700, color: accent }}>
                          {stock.ltp !== null ? `₹${formatPrice(stock.ltp)}` : '—'}
                        </span>
                        <span className="mono" style={{ fontSize: 11, color: accent }}>
                          {stock.change !== null ? `${chg >= 0 ? '+' : ''}₹${chg.toFixed(2)}` : stock.quality}
                        </span>
                      </div>

                      {/* Mini Line Chart */}
                      <div style={{ height: 48, width: '100%' }}>
                        {spark.length >= 2 ? (
                          <ResponsiveContainer width="100%" height="100%">
                            <LineChart data={spark} margin={{ top: 4, right: 2, left: 2, bottom: 2 }}>
                              <YAxis domain={[minP * 0.999, maxP * 1.001]} hide />
                              <Tooltip
                                contentStyle={{ background: '#0f172a', border: '1px solid rgba(255,255,255,0.15)', borderRadius: 6, fontSize: 11, padding: '4px 8px' }}
                                formatter={(v: any) => [`₹${Number(v).toFixed(2)}`, stock.symbol]}
                                labelFormatter={() => ''}
                              />
                              <Line
                                type="monotone"
                                dataKey="p"
                                stroke={accent}
                                strokeWidth={1.8}
                                dot={false}
                                isAnimationActive={false}
                              />
                            </LineChart>
                          </ResponsiveContainer>
                        ) : (
                          <div style={{ height: '100%', display: 'flex', alignItems: 'center', justifyContent: 'center', fontSize: 10.5, color: 'var(--text-muted)', borderBottom: '1px dashed rgba(255,255,255,0.08)' }}>
                            {stock.ltp !== null ? 'Awaiting trend bars' : 'No quote'}
                          </div>
                        )}
                      </div>

                      {/* Day Range Bar */}
                      <div>
                        <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10, color: 'var(--text-muted)', marginBottom: 3 }} className="mono">
                          <span>L: {stock.low !== null ? `₹${stock.low.toFixed(1)}` : '—'}</span>
                          <span>H: {stock.high !== null ? `₹${stock.high.toFixed(1)}` : '—'}</span>
                        </div>
                        <div style={{ position: 'relative', height: 5, borderRadius: 99, background: 'rgba(255,255,255,0.10)' }}>
                          <div
                            style={{
                              position: 'absolute',
                              left: 0,
                              top: 0,
                              bottom: 0,
                              width: `${rangePct}%`,
                              borderRadius: 99,
                              background: accent,
                              opacity: 0.55,
                            }}
                          />
                          {stock.ltp !== null && rangeSpan > 0 && (
                            <div
                              style={{
                                position: 'absolute',
                                top: '50%',
                                left: `${rangePct}%`,
                                transform: 'translate(-50%, -50%)',
                                width: 8,
                                height: 8,
                                borderRadius: '50%',
                                background: accent,
                                border: '1.5px solid #0b0f19',
                              }}
                            />
                          )}
                        </div>
                      </div>

                      {/* Fundamental / Technical / Sentimental 3-Bar Score */}
                      <UnderlyingScoreBars score={getScore(stock.symbol)} compact />

                      {/* Footer: Open / Prev Close / Provider */}
                      <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10, color: 'var(--text-muted)', paddingTop: 2 }} className="mono">
                        <span>O: {stock.open !== null ? stock.open.toFixed(1) : '—'} · PC: {stock.previousClose !== null ? stock.previousClose.toFixed(1) : '—'}</span>
                        <span>{stock.provider}</span>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        )}
      </ExpandableCard>
    </div>
  );
};
