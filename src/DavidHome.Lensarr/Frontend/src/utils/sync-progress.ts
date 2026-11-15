const phaseLabels: Record<string, string> = {
  queuing: 'Preparing import',
  reading: 'Reading provider data',
  readingCatalog: 'Reading library catalog',
  readingCounters: 'Reading user counters',
  readingHistory: 'Reading detailed history',
  readingActivity: 'Reading native activity',
  preparing: 'Preparing imported records',
  artwork: 'Checking cached artwork',
  waitingToSave: 'Waiting to save records',
  saving: 'Saving imported records',
  updatingReports: 'Updating reports',
  committing: 'Finishing save',
  reconcilingPeople: 'Reconciling people',
  reconcilingCatalog: 'Updating library reports',
  finalizing: 'Recording import outcome',
};

export const syncPhaseLabel = (phase: string): string =>
  phaseLabels[phase] ?? 'Importing library data';

export const syncDuration = (milliseconds: number): string => {
  const seconds = Math.floor(Math.max(0, Number.isFinite(milliseconds) ? milliseconds : 0) / 1000);
  if (seconds < 60) return `${seconds}s`;
  if (seconds < 3600) return `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
  return `${Math.floor(seconds / 3600)}h ${Math.floor((seconds % 3600) / 60)}m ${seconds % 60}s`;
};
