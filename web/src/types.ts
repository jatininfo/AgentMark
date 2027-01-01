export interface AuthStatus {
  authRequired: boolean;
  requireAuthForReads: boolean;
  authenticated: boolean;
  generatedAtUtc: string;
}

export interface Portfolio {
  portfolioId: string;
  ownerKey: string;
  name: string;
  type: string | number;
  status: string | number;
  createdAtUtc: string;
  maxRiskInr: number;
}

export interface PortfolioSummary {
  portfolioId: string;
  name: string;
  type: string | number;
  status: string | number;
  depositedInr: number;
  withdrawnInr: number;
  cashBalanceInr: number;
  openExposureInr: number;
  realizedPnlInr: number;
  unrealizedPnlInr: number;
  tradePnlInr: number;
  equityInr: number;
  availableBuyingPowerInr: number;
  portfolioRiskCapInr: number;
  totalPnlInr: number;
  calculatedAtUtc: string;
}

export interface PortfolioLedgerEntry {
  entryId: string;
  portfolioId: string;
  entryType: string;
  amountInr: number;
  balanceAfterInr: number;
  reference: string;
  notes: string | null;
  createdAtUtc: string;
  createdBy: string;
}

export interface PortfolioPositionItem {
  positionId: string;
  proposalId: string;
  portfolioId?: string | null;
  underlying: string;
  tradingSymbol: string;
  direction: string;
  entryPrice: number;
  exitPrice?: number | null;
  initialQuantity: number;
  remainingQuantity: number;
  isClosed: boolean;
  realizedPnlInr: number;
  strategyName?: string;
  executionMode?: string;
  exitReason?: string | null;
  openedAtUtc: string;
  closedAtUtc?: string | null;
}

export interface OverviewResponse {
  executionMode: string;
  isSystemHalted: boolean;
  haltReason: string | null;
  cooldownActive: boolean;
  sessionState: string;
  serverTimeUtc: string;
  serverTimeIst: string;
  feeds: {
    marketFeedConnected: boolean;
    orderFeedConnected: boolean;
    lastMarketTickAtUtc: string | null;
    lastMarketDisconnectCode: number | null;
  };
  instruments: {
    primaryUnderlying: string;
    activeFutureSymbol: string | null;
    activeFutureSecurityId: string | null;
    futuresLtp: number | null;
    spotLtp: number | null;
    scripMasterCount: number;
    scripMasterLastSyncedAtUtc: string | null;
  };
  pnl: {
    realizedInr: number;
    unrealizedInr: number;
    totalInr: number;
    capitalInr: number;
    maxRiskPerTradeInr: number;
    maxDailyDrawdownInr: number;
    drawdownUsedInr: number;
    drawdownUsedPct: number;
    returnOnCapitalPct: number;
  };
  risk: {
    consecutiveLosses: number;
    maxConsecutiveLosses: number;
    openPositions: number;
    maxOpenPositions: number;
  };
  vix: {
    current: number;
    slope5Day: number;
    regimeLabel: string;
    lowThreshold: number;
    highThreshold: number;
  };
  activity: {
    pendingProposalsCount: number;
    latestProposalAtUtc: string | null;
    latestSignalAtUtc: string | null;
    latestSignalSummary: string | null;
    closedTradesCount: number;
    winRatePct: number;
    recentProposalStatus: Record<string, number>;
  };
  pipelineDiagnostics?: {
    warmupBars: number;
    minWarmupBars: number;
    optionChainSnapshots: number;
    lastOptionChainAtUtc: string | null;
    totalSignalEvaluations: number;
    passedSignalsCount: number;
    signalGateCounts: Record<string, number>;
    autoExecuteInPaperMode: boolean;
    autoExecuteInLiveMode: boolean;
    autoExecuteScannerSignals: boolean;
  };
  services: {
    aiEnabled: boolean;
    aiModel: string;
    telegramConfigured: boolean;
  };
  generatedAtUtc: string;
  portfolio?: PortfolioSummary | null;
}

export interface DependencyCheck {
  name: string;
  status: 'healthy' | 'degraded' | 'unhealthy' | 'skipped' | string;
  critical: boolean;
  latencyMs: number | null;
  detail: string;
}

export interface HealthResponse {
  status: string;
  executionMode: string;
  checkedAtUtc: string;
  dependencies: DependencyCheck[];
}

export interface ServiceVersionItem {
  name: string;
  role: string;
  version: string;
  buildNumber: string;
  assemblyVersion: string;
}

export interface SystemVersionResponse {
  application: string;
  version: string;
  buildNumber: string;
  runtime: string;
  environment: string;
  checkedAtUtc: string;
  services: ServiceVersionItem[];
}

export interface OpenPosition {
  positionId: string;
  proposalId: string;
  portfolioId?: string | null;
  underlying: string;
  futuresSecurityId: string;
  optionSecurityId: string;
  tradingSymbol: string;
  direction: string;
  entryPrice: number;
  currentLtp: number;
  hasLiveLtp: boolean;
  ltpUpdatedAtUtc?: string | null;
  ltpAgeSeconds?: number | null;
  initialQuantity: number;
  remainingQuantity: number;
  lotSize: number;
  lotsRemaining: number;
  unrealizedPnlInr: number;
  tradePnlInr: number;
  returnPct: number;
  structuralSlFutures: number;
  sessionVwapAtEntry: number;
  hardSlPrice: number;
  target1Price: number;
  hardSlPct: number;
  timeStopMinutes: number;
  timeStopTargetPct: number;
  elapsedMinutes: number;
  timeStopProgressPct: number;
  brokerHardSlOrderId: string | null;
  isTarget1Hit: boolean;
  isBreakevenMoved: boolean;
  realizedPnlInr: number;
  strategyName?: string;
  executionMode?: string;
  maxFavorableExcursionPct?: number;
  maxAdverseExcursionPct?: number;
  maxRiskInr?: number;
  openedAtUtc: string;
}

export interface ClosedPosition {
  positionId: string;
  proposalId: string;
  portfolioId?: string | null;
  underlying: string;
  tradingSymbol: string;
  direction: string;
  entryPrice: number;
  exitPrice: number | null;
  initialQuantity: number;
  lotSize: number;
  hardSlPrice: number;
  target1Price: number;
  isTarget1Hit: boolean;
  isBreakevenMoved: boolean;
  realizedPnlInr: number;
  strategyName?: string;
  executionMode?: string;
  maxFavorableExcursionPct?: number;
  maxAdverseExcursionPct?: number;
  exitReason: string;
  openedAtUtc: string;
  closedAtUtc: string | null;
  durationMinutes: number | null;
}

export interface DailyPnlPoint {
  dateIst: string;
  realizedPnlInr: number;
  cumulativePnlInr: number;
  trades: number;
  wins: number;
}

export interface PositionsResponse {
  openPositions: OpenPosition[];
  totalUnrealizedPnlInr: number;
  totalOpenTradePnlInr: number;
  closedPositions: ClosedPosition[];
  stats: {
    totalTrades: number;
    wins: number;
    losses: number;
    winRatePct: number;
    totalRealizedPnlInr: number;
    avgWinInr: number;
    avgLossInr: number;
    profitFactor: number;
    bestTradeInr: number;
    worstTradeInr: number;
    dailyPnlSeries: DailyPnlPoint[];
  };
  portfolioSummaries?: PortfolioSummary[];
  dbError?: string | null;
  generatedAtUtc: string;
}

export interface ProposalItem {
  proposalId: string;
  signalId: string;
  underlying: string;
  direction: string;
  contract: {
    securityId: string;
    tradingSymbol: string;
    expiryDate: string;
    tradingDaysToExpiry: number;
    strikePrice: number;
    useNextWeeklyExpiry: boolean;
    regime: string;
    ltp: number;
    delta: number;
    gamma: number;
    theta: number;
    vega: number;
    impliedVolatility: number;
    openInterest: number;
    bidAskSpreadPct: number;
    lotSize: number;
    efficiencyScore: number;
    recommendedLots: number;
    timeStopMinutes: number;
    timeStopTargetPct: number;
    hardSlPct: number;
    targetOneRrRatio: number;
    selectionReason: string;
  };
  quantity: number;
  lots: number;
  entryPrice: number;
  hardSlPrice: number;
  target1Price: number;
  structuralSlFutures: number;
  maxRiskInr: number;
  aiConfidenceScore: number;
  aiApprovalMode: string;
  aiCalibratedScore: number;
  aiMinimumScore: number;
  aiApprovedForExecution: boolean;
  aiUsedFallback: boolean;
  aiAlignment: string;
  aiDisagreement: boolean;
  aiHistoricalSampleCount: number;
  aiGateAllowed: boolean;
  aiGateReason: string | null;
  aiRationale: string[];
  status: string;
  isActionable: boolean;
  remainingSeconds: number;
  totalTtlSeconds: number;
  createdAtUtc: string;
  expiresAtUtc: string;
  decidedAtUtc: string | null;
  decisionNotes: string | null;
  telegramMessageId: number | null;
}

export interface ProposalsResponse {
  items: ProposalItem[];
  statusBreakdown: Record<string, number>;
  pendingCount: number;
  dbError?: string | null;
  generatedAtUtc: string;
}

export interface BrokerOrder {
  brokerOrderId: string;
  correlationId: string | null;
  securityId: string;
  side: string;
  status: string;
  averageTradedPrice: number;
  filledQuantity: number;
  remainingQuantity: number;
  rejectionReason: string | null;
  updatedAtUtc: string;
}

export interface OrderAuditItem {
  auditId: string;
  proposalId: string;
  correlationId: string;
  brokerOrderId: string | null;
  securityId: string;
  tradingSymbol: string;
  side: string;
  orderType: string;
  quantity: number;
  requestedPrice: number;
  triggerPrice: number;
  fillPrice: number | null;
  status: string;
  executionMode: string;
  errorMessage: string | null;
  createdAtUtc: string;
}

export interface OrdersResponse {
  executionMode: string;
  brokerOrders: BrokerOrder[];
  auditLogs: OrderAuditItem[];
  statusBreakdown: Record<string, number>;
  brokerError?: string | null;
  dbError?: string | null;
  generatedAtUtc: string;
}

export interface SignalItem {
  logId: string;
  signalId: string;
  strategyName: string;
  underlying: string;
  direction: string;
  futuresPrice: number;
  rvol: number;
  vix: number;
  vix5DaySlope: number;
  passedFilters: boolean;
  outcomeReason: string;
  gateStage?: string;
  executionMode?: string;
  sessionVwap?: number;
  ema20?: number;
  squeezeBarsCount?: number;
  candleClosePosition?: number;
  atr5m?: number;
  proposalId?: string | null;
  executePrice?: number;
  stopLossPrice?: number;
  targetPrice?: number;
  riskRewardRatio?: number;
  recordedAtUtc: string;
}

export interface SignalsResponse {
  items: SignalItem[];
  summary: {
    total: number;
    passedCount: number;
    blockedCount: number;
    passRatePct: number;
    avgRvol: number;
    topReasons: Array<{ reason: string; count: number; passed: boolean }>;
    gateBreakdown?: Array<{ gate: string; count: number; passed: boolean }>;
    strategies?: string[];
  };
  dbError?: string | null;
  generatedAtUtc: string;
}

export interface GateCountItem {
  gateStage: string;
  count: number;
  pctOfTotal: number;
}

export interface BucketPerformanceItem {
  key: string;
  trades: number;
  wins: number;
  losses: number;
  winRatePct: number;
  netPnlInr: number;
  avgRMultiple: number;
}

export interface EquityPointItem {
  dateIst: string;
  netPnlInr: number;
  cumulativeNetPnlInr: number;
  trades: number;
  wins: number;
}

export interface TradePerformanceItem {
  positionId: string;
  proposalId: string;
  signalId: string | null;
  strategyName: string;
  executionMode: string;
  underlying: string;
  tradingSymbol: string;
  direction: string;
  entryWindow: string;
  outcome: 'WIN' | 'LOSS' | 'BREAKEVEN' | 'OPEN' | string;
  isClosed: boolean;
  initialQuantity: number;
  lots: number;
  entryPrice: number;
  exitPrice: number | null;
  currentLtp: number;
  hardSlPrice: number;
  target1Price: number;
  maxRiskInr: number;
  grossPnlInr: number;
  estimatedCostInr: number;
  netPnlInr: number;
  returnPct: number;
  rMultiple: number;
  mfePct: number;
  maePct: number;
  isTarget1Hit: boolean;
  isBreakevenMoved: boolean;
  exitReason: string;
  durationMinutes: number | null;
  signalRvol: number | null;
  signalVix: number | null;
  squeezeBarsCount: number | null;
  candleClosePosition: number | null;
  aiConfidenceScore: number | null;
  regime: string | null;
  openedAtUtc: string;
  closedAtUtc: string | null;
}

export interface StrategyPerformanceSummary {
  strategyName: string;
  sourceType: string;
  totalEvaluations: number;
  signalsPassed: number;
  signalsBlocked: number;
  signalPassRatePct: number;
  proposalsTotal: number;
  proposalsFilled: number;
  proposalsRejected: number;
  proposalsExpired: number;
  proposalsRiskAborted: number;
  proposalFillRatePct: number;
  totalTrades: number;
  openTrades: number;
  closedTrades: number;
  wins: number;
  losses: number;
  breakeven: number;
  winRatePct: number;
  grossProfitInr: number;
  grossLossInr: number;
  totalGrossPnlInr: number;
  totalEstimatedCostInr: number;
  totalNetPnlInr: number;
  unrealizedNetPnlInr: number;
  profitFactor: number;
  expectancyInr: number;
  expectancyR: number;
  avgWinInr: number;
  avgLossInr: number;
  payoffRatio: number;
  bestTradeInr: number;
  worstTradeInr: number;
  avgRMultiple: number;
  maxDrawdownInr: number;
  maxDrawdownPct: number;
  maxConsecutiveWins: number;
  maxConsecutiveLosses: number;
  avgDurationMinutes: number;
  avgMfePct: number;
  avgMaePct: number;
  gateBreakdown: GateCountItem[];
  byDirection: BucketPerformanceItem[];
  byExitReason: BucketPerformanceItem[];
  byEntryWindow: BucketPerformanceItem[];
  equityCurve: EquityPointItem[];
}

export interface PerformanceResponse {
  overall: StrategyPerformanceSummary;
  byStrategy: StrategyPerformanceSummary[];
  trades: TradePerformanceItem[];
  availableStrategies: string[];
  costPerLotRoundTripInr: number;
  capitalInr: number;
  dbError?: string | null;
  generatedAtUtc: string;
}

export interface EnrichedCandle {
  timeUtc: string;
  unixSeconds: number;
  open: number;
  high: number;
  low: number;
  close: number;
  volume: number;
  isClosed: boolean;
  ema9: number | null;
  ema20: number | null;
  bbUpper: number | null;
  bbLower: number | null;
  kcUpper: number | null;
  kcLower: number | null;
  atr5: number | null;
  rvol: number;
  isSqueezed: boolean;
}

export interface CandlesResponse {
  securityId: string | null;
  tradingSymbol: string | null;
  underlying: string;
  timeframe: string;
  sessionVwap: number;
  lastCandleAtUtc?: string | null;
  candles: EnrichedCandle[];
  positionLevels: Array<{
    tradingSymbol: string;
    direction: string;
    structuralSlFutures: number;
    sessionVwapAtEntry: number;
  }>;
  message?: string | null;
  generatedAtUtc: string;
}

export interface StrikeSide {
  securityId: string;
  lastPrice: number;
  averagePrice: number;
  impliedVolatility: number;
  openInterest: number;
  oiChange: number;
  previousOpenInterest: number;
  volume: number;
  topBidPrice: number;
  topBidQuantity: number;
  topAskPrice: number;
  topAskQuantity: number;
  bidAskSpreadPct: number;
  previousClosePrice: number;
  greeks: { delta: number; theta: number; gamma: number; vega: number } | null;
}

export interface OptionChainResponse {
  available: boolean;
  underlying: string;
  expiryDate?: string;
  underlyingLastPrice?: number;
  atmStrike?: number;
  maxPainStrike?: number;
  maxPainDistancePts?: number;
  maxCallOiStrike?: number | null;
  maxCallOi?: number;
  maxPutOiStrike?: number | null;
  maxPutOi?: number;
  topCallOiChgStrike?: number | null;
  topCallOiChg?: number;
  topPutOiChgStrike?: number | null;
  topPutOiChg?: number;
  atmIv?: number;
  atmStraddlePrice?: number;
  expectedMovePct?: number;
  lowerBreakeven?: number;
  upperBreakeven?: number;
  totalCallOi?: number;
  totalPutOi?: number;
  totalCallOiChange?: number;
  totalPutOiChange?: number;
  totalCallVol?: number;
  totalPutVol?: number;
  pcrOi?: number;
  pcrVolume?: number;
  pcrSentiment?: string;
  oiCatalystCe?: { isCatalystPresent: boolean; callOiChange15m: number; putOiChange15m: number; reason: string };
  oiCatalystPe?: { isCatalystPresent: boolean; callOiChange15m: number; putOiChange15m: number; reason: string };
  capturedAtUtc?: string;
  message?: string;
  strikes: Array<{
    strikePrice: number;
    isAtm: boolean;
    call: StrikeSide | null;
    put: StrikeSide | null;
  }>;
  generatedAtUtc: string;
}

export interface FundsResponse {
  configured: boolean;
  available: boolean;
  cached?: boolean;
  availableBalance?: number;
  utilizedMargin?: number;
  collateralAmount?: number;
  withdrawableBalance?: number;
  capturedAtUtc?: string;
  message?: string;
  generatedAtUtc: string;
}

export interface ConfigResponse {
  trading: Record<string, unknown>;
  risk: Record<string, unknown>;
  strategy: Record<string, unknown>;
  integrations: {
    dhan: Record<string, unknown>;
    telegram: Record<string, unknown>;
    ai: Record<string, unknown>;
    infrastructure: Record<string, unknown>;
    dashboard: Record<string, unknown>;
  };
  generatedAtUtc: string;
}
