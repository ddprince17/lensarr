import type { CleanupAction } from '../models/cleanup-action';

export function cleanupActionSummary(action: CleanupAction): string {
  if (action.kind === 'delete') {
    return `Delete ${action.fileCount} reviewed file${action.fileCount === 1 ? '' : 's'}`;
  }
  if (action.episodeMonitoring === null) {
    return 'Unmonitor whole title';
  }
  if (action.episodeMonitoring === undefined) {
    return 'Unmonitor scope unavailable';
  }
  if (typeof action.monitoringEpisodeCount !== 'number') {
    return 'Unmonitor exact episodes (count unavailable)';
  }
  return `Unmonitor ${action.monitoringEpisodeCount} exact episode${action.monitoringEpisodeCount === 1 ? '' : 's'}`;
}
