/** Public preparation facts; phase messages contain no library or connection data. */
export interface StartupStatus {
  status: 'pending' | 'running' | 'ready' | 'failed' | 'cancelled';
  phase: string;
  message: string;
  identityReady: boolean;
  ready: boolean;
  completedSteps: number;
  totalSteps: number;
  elapsedMilliseconds: number;
  phaseElapsedMilliseconds: number;
  errorCode: string | null;
}
