import { useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { UnderlyingScoreBreakdown } from '../typesUniversal';

export function normalizeUnderlyingSymbol(raw?: string | null): string {
  if (!raw) return '';
  let clean = raw.trim().toUpperCase();
  if (clean.endsWith('-EQ')) clean = clean.slice(0, -3);
  if (clean.startsWith('NIFTY 50') || clean === 'NIFTY50') return 'NIFTY';
  if (clean.startsWith('BANK NIFTY') || clean === 'NIFTY BANK') return 'BANKNIFTY';
  if (clean.startsWith('INDIA VIX')) return 'INDIAVIX';
  const match = clean.match(/^([A-Z&\-.]+?)(?:\d{2}[A-Z]{3}|\d+(?:CE|PE)?$|FUT$|-EQ$)/);
  if (match && match[1].length >= 2) return match[1];
  return clean;
}

export function useUnderlyingScores(rawSymbols: Array<string | null | undefined>) {
  const normalizedList = useMemo(() => {
    const set = new Set<string>();
    for (const s of rawSymbols) {
      const norm = normalizeUnderlyingSymbol(s);
      if (norm && norm !== 'INDIAVIX') set.add(norm);
    }
    return Array.from(set).sort().slice(0, 60);
  }, [rawSymbols.join('|')]);

  const query = useQuery({
    queryKey: ['underlying-scores', normalizedList.join(',')],
    queryFn: () =>
      api.get<{ items: Record<string, UnderlyingScoreBreakdown>; count: number; generatedAtUtc: string }>(
        `/api/v1/scores?symbols=${encodeURIComponent(normalizedList.join(','))}`
      ),
    enabled: normalizedList.length > 0,
    staleTime: 120_000,
    refetchInterval: 180_000,
  });

  const getScore = (symbol?: string | null): UnderlyingScoreBreakdown | undefined => {
    const norm = normalizeUnderlyingSymbol(symbol);
    if (!norm) return undefined;
    const map = query.data?.items;
    if (!map) return undefined;
    return map[norm] ?? map[norm.toUpperCase()] ?? map[norm.toLowerCase()];
  };

  return {
    scores: query.data?.items ?? {},
    getScore,
    isLoading: query.isLoading,
  };
}
