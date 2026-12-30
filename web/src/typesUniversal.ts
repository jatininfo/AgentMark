export interface ProviderRegistryEntry {
  providerId: string;
  providerName: string;
  providerType: string;
  enabled: boolean;
  priority: number;
  isPrimary: boolean;
  supportedDatasets: string[];
  rateLimitPerSecond: number;
  healthStatus: string;
  lastSuccessUtc: string | null;
  lastError: string | null;
  lastCheckedUtc: string | null;
  secretReference: string;
  isConfigured: boolean;
}

export interface StrategyDescriptorItem {
  strategyId: string;
  displayName: string;
  category: string;
  description: string;
  version: string;
  timeframe: string | number;
  enabled: boolean;
  signalsGeneratedToday: number;
  lastEvaluatedAtUtc: string | null;
  lastSignalAtUtc: string | null;
  lastOutcomeReason: string | null;
}

export interface UnderlyingScoreBreakdown {
  symbol: string;
  fundamentalScore: number;
  technicalScore: number;
  sentimentalScore: number;
  compositeScore: number;
  hasFundamentals: boolean;
  hasTechnicals: boolean;
  hasSentiment: boolean;
  fundamentalSummary: string;
  technicalSummary: string;
  sentimentalSummary: string;
  computedAtUtc: string;
  assetClass?: string;
  weights?: string;
}

export interface NewsSentiment {
  symbol?: string | null;
  overallSentiment: number;
  totalEvents: number;
  evidence?: string;
  byGeography: Array<{ geography: string; count: number; avgSentiment: number }>;
}

export interface DataQualityIssue {
  dataset: string;
  status: string | number;
  reason: string;
  dataTimestampUtc?: string | null;
  provider?: string | null;
}

export interface SetupScore {
  technicalScore: number;
  fundamentalScore: number;
  sentimentScore: number;
  volumeScore: number;
  liquidityScore: number;
  rawScore: number;
  maxPossibleScore: number;
  missingDataPenalty: number;
  dataCoveragePct: number;
  combinedScore: number;
  explanation: string;
}

export interface RiskAssessment {
  decision: string;
  capitalInr: number;
  maxAllowedLossInr: number;
  stopPoints: number;
  lotSize: number;
  recommendedLots: number;
  grossRiskInr: number;
  estimatedChargesInr: number;
  estimatedSlippageInr: number;
  totalRiskInr: number;
  rewardRiskRatio: number;
  assumptions: string;
  rejectionReasons: string[];
  riskConfigVersion: string;
}

export interface ScannerCandidateResult {
  candidateId: string;
  instrumentId: string;
  symbol: string;
  direction: string;
  referencePrice: number | null;
  entryLower: number | null;
  entryUpper: number | null;
  stopLoss: number | null;
  target1: number | null;
  target2: number | null;
  rewardRisk: number | null;
  score: SetupScore;
  risk: RiskAssessment | null;
  stage: string | number;
  tradeDecision: string;
  explanation: string;
  evidence: string[];
  missingFields: string[];
  invalidationConditions: string[];
  provider: string;
  quality: string | number;
  dataTimestampUtc: string;
  metadataJson: string;
}

export interface ScannerRunRecord {
  runId: string;
  scannerId: string;
  displayName: string;
  sessionDateIst: string;
  ruleVersion: string;
  configVersion: string;
  status: string | number;
  candidatesFound: number;
  candidatesRejected: number;
  startedAtUtc: string;
  completedAtUtc: string;
  triggerSource: string;
  traceId: string;
  dataQualityIssues: DataQualityIssue[];
  candidates: ScannerCandidateResult[];
  summaryJson?: string | null;
}

export interface ScannerSummaryItem {
  scannerId: string;
  displayName: string;
  category: string;
  description: string;
  ruleVersion: string;
  enabled: boolean;
  scheduleDescription: string;
  requiredDatasets: string[];
  recommendationsOnly: boolean;
  isRunning: boolean;
  lastRun: {
    runId: string;
    status: string;
    sessionDateIst: string;
    candidatesFound: number;
    candidatesRejected: number;
    completedAtUtc: string;
    triggerSource: string;
    issueCount: number;
  } | null;
}

export interface MarketIndicesResponse {
  session: {
    sessionDateIst: string;
    isTradingDay: boolean;
    isHoliday: boolean;
    holidayName: string | null;
    source: string;
  };
  isMarketOpen: boolean;
  latestCompletedSession: string;
  upcomingHolidays: Array<{ sessionDateIst: string; holidayName: string | null }>;
  indices: Array<{
    symbol: string;
    securityId: string;
    ltp: number | null;
    slope5Day?: number;
    regime?: string;
    provider: string;
    quality: string;
  }>;
  generatedAtUtc: string;
}

export interface BreadthResponse {
  available: boolean;
  breadth: {
    sessionDateIst: string;
    universe: string;
    advancers: number;
    decliners: number;
    unchanged: number;
    advanceDeclineRatio: number;
    new52WeekHighs: number;
    new52WeekLows: number;
    aboveSma20: number;
    aboveSma50: number;
    aboveSma200: number;
    totalEvaluated: number;
    provider: string;
    quality: string | number;
    capturedAtUtc: string;
  } | null;
  generatedAtUtc: string;
}

export interface OiMoverItem {
  symbol: string;
  segment: string;
  direction: string;
  lastPrice: number;
  priceChangePct: number;
  openInterest: number;
  oiChange: number;
  oiChangePct: number;
  interpretation: string;
  provider: string;
  capturedAtUtc: string;
}

export interface NewsItem {
  eventId: string;
  headline: string;
  source: string;
  url: string | null;
  excerpt: string | null;
  publishedAtUtc: string;
  ingestedAtUtc: string;
  expiresAtUtc: string | null;
  geography: string;
  category: string;
  credibilityScore: number;
  severity: string | number;
  sentimentScore: number;
  indiaSensitivityScore: number;
  verificationStatus: string | number;
  affectedEntities: string[];
  affectedSectors: string[];
  affectedCommodities: string[];
  impact?: 'POSITIVE' | 'NEGATIVE' | 'NEUTRAL' | string;
  impactColor?: 'GREEN' | 'RED' | 'AMBER' | string;
}

export interface MacroSnapshot {
  giftNifty: number | null;
  usSp500ChangePct: number | null;
  usNasdaqChangePct: number | null;
  nikkeiChangePct: number | null;
  hangSengChangePct: number | null;
  usdInr: number | null;
  brentCrude: number | null;
  wtiCrude: number | null;
  us10YearYield: number | null;
  india10YearYield: number | null;
  provider: string;
  quality: string | number;
  capturedAtUtc: string;
}

export interface WatchlistDto {
  watchlistId: string;
  name: string;
  description: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  itemCount: number;
}

export interface WatchlistItemDto {
  itemId: string;
  watchlistId: string;
  symbol: string;
  scannerId: string;
  direction: string;
  referencePrice: number;
  currentPrice: number | null;
  stopLoss: number | null;
  target1: number | null;
  originalScore: number | null;
  latestScore: number | null;
  stage: string | number;
  returnPct: number | null;
  niftyRelativeReturnPct: number | null;
  invalidationReason: string | null;
  provider: string;
  firstRecommendedAtUtc: string;
  lastUpdatedAtUtc: string;
}

export interface BacktestRunSummary {
  backtestId: string;
  scannerId: string;
  symbol: string;
  ruleVersion: string;
  fromDate: string;
  toDate: string;
  totalTrades: number;
  wins: number;
  losses: number;
  winRatePct: number;
  profitFactor: number;
  expectancyInr: number;
  maxDrawdownInr: number;
  totalNetPnlInr: number;
  returnOnRiskPct: number;
  falsePositiveRatePct: number;
  costPerLotInr: number;
  assumptions: string;
  executedAtUtc: string;
}

export interface BacktestTradeDetail {
  tradeNumber: number;
  direction: string;
  entryDate: string;
  exitDate: string;
  entryPrice: number;
  stopLoss: number;
  targetPrice: number;
  exitPrice: number;
  quantity: number;
  grossPnlInr: number;
  costInr: number;
  netPnlInr: number;
  rMultiple: number;
  exitReason: string;
}

export interface BacktestEquityPoint {
  date: string;
  tradeNetPnlInr: number;
  cumulativeNetPnlInr: number;
  drawdownInr: number;
}

export interface BacktestRunResult {
  succeeded: boolean;
  error?: string;
  summary?: BacktestRunSummary;
  dataSource?: string;
  interval?: string;
  barsEvaluated?: number;
  trades?: BacktestTradeDetail[];
  equityCurve?: BacktestEquityPoint[];
  generatedAtUtc: string;
}

export const enumLabel = (val: string | number | undefined, map: string[]): string => {
  if (val === undefined || val === null) return '—';
  if (typeof val === 'string') return val;
  return map[val] ?? String(val);
};

export const QUALITY_NAMES = ['Valid', 'Stale', 'Missing', 'Partial', 'Conflicted', 'Invalid', 'Provisional'];
export const RUN_STATUS_NAMES = ['Queued', 'Running', 'Completed', 'Partial', 'Failed', 'Cancelled', 'SkippedNoSession'];
export const STAGE_NAMES = ['Discovery', 'Watch', 'EarlyRecovery', 'ConfirmedRecovery', 'Breakout', 'TradeIn', 'Exit', 'Invalidated'];
export const SEVERITY_NAMES = ['Low', 'Medium', 'High', 'Critical'];
export const VERIFICATION_NAMES = ['Fact', 'Attributed', 'Unverified'];
