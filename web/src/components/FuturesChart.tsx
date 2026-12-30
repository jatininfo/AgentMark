import React, { useEffect, useRef } from 'react';
import {
  CandlestickSeries,
  ColorType,
  HistogramSeries,
  LineSeries,
  LineStyle,
  createChart,
  createSeriesMarkers,
  type IChartApi,
  type UTCTimestamp,
} from 'lightweight-charts';
import type { CandlesResponse } from '../types';

interface Props {
  data: CandlesResponse;
  showEma: boolean;
  showBands: boolean;
  showVwap: boolean;
  height?: number;
}

export const FuturesChart: React.FC<Props> = ({ data, showEma, showBands, showVwap, height = 380 }) => {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const chartRef = useRef<IChartApi | null>(null);

  useEffect(() => {
    const el = containerRef.current;
    if (!el || data.candles.length === 0) return;

    const chart = createChart(el, {
      layout: {
        background: { type: ColorType.Solid, color: '#0d121a' },
        textColor: '#94a3b8',
        fontFamily: "'JetBrains Mono', monospace",
        fontSize: 11,
      },
      grid: {
        vertLines: { color: 'rgba(148, 163, 184, 0.08)' },
        horzLines: { color: 'rgba(148, 163, 184, 0.08)' },
      },
      rightPriceScale: {
        borderColor: 'rgba(148, 163, 184, 0.16)',
      },
      timeScale: {
        borderColor: 'rgba(148, 163, 184, 0.16)',
        timeVisible: true,
        secondsVisible: false,
      },
      crosshair: {
        vertLine: { color: 'rgba(56, 189, 248, 0.45)', style: LineStyle.Dashed },
        horzLine: { color: 'rgba(56, 189, 248, 0.45)', style: LineStyle.Dashed },
      },
      width: el.clientWidth > 0 ? el.clientWidth : undefined,
      height,
    });
    chartRef.current = chart;

    // Deduplicate & sort strictly ascending by unixSeconds for Lightweight Charts.
    const seen = new Set<number>();
    const sorted = [...data.candles]
      .sort((a, b) => a.unixSeconds - b.unixSeconds)
      .filter((c) => {
        if (seen.has(c.unixSeconds)) return false;
        seen.add(c.unixSeconds);
        return true;
      });

    const candleSeries = chart.addSeries(CandlestickSeries, {
      upColor: '#10b981',
      downColor: '#ef4444',
      borderUpColor: '#10b981',
      borderDownColor: '#ef4444',
      wickUpColor: '#10b981',
      wickDownColor: '#ef4444',
    });

    candleSeries.setData(
      sorted.map((c) => ({
        time: c.unixSeconds as UTCTimestamp,
        open: c.open,
        high: c.high,
        low: c.low,
        close: c.close,
      })),
    );

    const squeezeMarkers = sorted
      .filter((c) => c.isSqueezed)
      .map((c) => ({
        time: c.unixSeconds as UTCTimestamp,
        position: 'belowBar' as const,
        color: '#f59e0b',
        shape: 'circle' as const,
        text: 'SQ',
      }));
    if (squeezeMarkers.length > 0) {
      createSeriesMarkers(candleSeries, squeezeMarkers);
    }

    // Volume histogram at bottom 18%
    const volSeries = chart.addSeries(HistogramSeries, {
      priceFormat: { type: 'volume' },
      priceScaleId: '',
    });
    volSeries.priceScale().applyOptions({
      scaleMargins: { top: 0.82, bottom: 0 },
    });
    volSeries.setData(
      sorted.map((c) => ({
        time: c.unixSeconds as UTCTimestamp,
        value: c.volume,
        color: c.close >= c.open ? 'rgba(16, 185, 129, 0.28)' : 'rgba(239, 68, 68, 0.28)',
      })),
    );

    if (showEma) {
      const ema9 = chart.addSeries(LineSeries, {
        color: '#38bdf8',
        lineWidth: 1,
        title: 'EMA 9',
      });
      ema9.setData(
        sorted
          .filter((c) => c.ema9 !== null)
          .map((c) => ({ time: c.unixSeconds as UTCTimestamp, value: c.ema9 as number })),
      );

      const ema20 = chart.addSeries(LineSeries, {
        color: '#f59e0b',
        lineWidth: 1,
        title: 'EMA 20',
      });
      ema20.setData(
        sorted
          .filter((c) => c.ema20 !== null)
          .map((c) => ({ time: c.unixSeconds as UTCTimestamp, value: c.ema20 as number })),
      );
    }

    if (showBands) {
      const bbUp = chart.addSeries(LineSeries, {
        color: 'rgba(148, 163, 184, 0.55)',
        lineWidth: 1,
        lineStyle: LineStyle.Dotted,
        title: 'BB+',
      });
      bbUp.setData(
        sorted
          .filter((c) => c.bbUpper !== null)
          .map((c) => ({ time: c.unixSeconds as UTCTimestamp, value: c.bbUpper as number })),
      );

      const bbLow = chart.addSeries(LineSeries, {
        color: 'rgba(148, 163, 184, 0.55)',
        lineWidth: 1,
        lineStyle: LineStyle.Dotted,
        title: 'BB-',
      });
      bbLow.setData(
        sorted
          .filter((c) => c.bbLower !== null)
          .map((c) => ({ time: c.unixSeconds as UTCTimestamp, value: c.bbLower as number })),
      );

      const kcUp = chart.addSeries(LineSeries, {
        color: 'rgba(20, 184, 166, 0.45)',
        lineWidth: 1,
        lineStyle: LineStyle.Dashed,
        title: 'KC+',
      });
      kcUp.setData(
        sorted
          .filter((c) => c.kcUpper !== null)
          .map((c) => ({ time: c.unixSeconds as UTCTimestamp, value: c.kcUpper as number })),
      );

      const kcLow = chart.addSeries(LineSeries, {
        color: 'rgba(20, 184, 166, 0.45)',
        lineWidth: 1,
        lineStyle: LineStyle.Dashed,
        title: 'KC-',
      });
      kcLow.setData(
        sorted
          .filter((c) => c.kcLower !== null)
          .map((c) => ({ time: c.unixSeconds as UTCTimestamp, value: c.kcLower as number })),
      );
    }

    if (showVwap && data.sessionVwap > 0) {
      candleSeries.createPriceLine({
        price: data.sessionVwap,
        color: '#22d3ee',
        lineWidth: 1,
        lineStyle: LineStyle.Dashed,
        axisLabelVisible: true,
        title: 'VWAP',
      });
    }

    data.positionLevels.forEach((lvl) => {
      if (lvl.structuralSlFutures > 0) {
        candleSeries.createPriceLine({
          price: lvl.structuralSlFutures,
          color: '#ef4444',
          lineWidth: 2,
          lineStyle: LineStyle.Solid,
          axisLabelVisible: true,
          title: `SL ${lvl.direction}`,
        });
      }
    });

    chart.timeScale().fitContent();

    const observer = new ResizeObserver((entries) => {
      const width = entries[0]?.contentRect.width;
      if (width && width > 0) {
        chart.applyOptions({ width });
      }
    });
    observer.observe(el);

    return () => {
      observer.disconnect();
      chart.remove();
      chartRef.current = null;
    };
  }, [data, showEma, showBands, showVwap, height]);

  return <div ref={containerRef} style={{ width: '100%', height }} />;
};
