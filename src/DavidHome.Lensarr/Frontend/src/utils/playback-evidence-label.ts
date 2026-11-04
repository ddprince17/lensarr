/** Duration evidence stays separate from progress and completion claims. */
export function playbackEvidenceLabel(evidence: string): string {
  switch (evidence) {
    case 'detailedSession':
      return 'Measured playback session';
    case 'observedSession':
      return 'Observed playback session';
    case 'nativeHistory':
      return 'Native playback history';
    default:
      return 'Imported playback record';
  }
}
