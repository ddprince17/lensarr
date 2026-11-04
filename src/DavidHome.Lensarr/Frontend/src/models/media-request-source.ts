/** Import health only; source credentials and provider errors are never returned. */
export interface MediaRequestSource {
  connectionId: string;
  name: string;
  lastSuccessfulSync: string | null;
  state: 'current' | 'stale' | 'unavailable' | 'notImported' | 'disabled' | 'incomplete';
}
