import type { LibraryAccessReason } from './library-access-reason';
export interface LibraryAccessSource {
  connectionId: string;
  connectionName: string;
  provider: 'plex' | 'jellyfin' | 'tautulli' | 'seerr' | 'radarr' | 'sonarr';
  accountName: string;
  status: 'verified' | 'denied' | 'unknown' | 'notApplicable';
  reason: LibraryAccessReason;
  observedAt: string | null;
  verifiedAt: string | null;
}
