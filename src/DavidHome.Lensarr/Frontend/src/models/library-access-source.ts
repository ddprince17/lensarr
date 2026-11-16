import type { LibraryAccessReason } from './library-access-reason';
export interface LibraryAccessSource {
  connectionId: string;
  connectionName: string;
  provider: 'plex' | 'jellyfin';
  accountName: string;
  status: 'verified' | 'denied' | 'unknown';
  reason: LibraryAccessReason;
  observedAt: string | null;
  verifiedAt: string | null;
}
