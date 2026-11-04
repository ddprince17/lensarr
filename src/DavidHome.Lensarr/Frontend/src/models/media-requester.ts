/** One retained Seerr request; repeated requests and season provenance remain separate. */
export interface MediaRequester {
  id: string;
  connectionId: string;
  personId: string | null;
  name: string | null;
  identity: 'linked' | 'unmapped' | 'unavailable';
  requestedAt: string | null;
  lastObservedAt: string | null;
  status: string;
  seasons: number[];
  is4K: boolean;
}
