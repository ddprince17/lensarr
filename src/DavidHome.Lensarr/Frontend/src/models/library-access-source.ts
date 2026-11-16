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
  syncSucceeded?: boolean;
  syncFailed?: boolean;
  lastSuccessfulSync?: string | null;
  diagnostic?: {
    stage: 'plexShare' | 'plexCatalog' | 'plexDirectory' | 'permissionRefresh';
    code:
      | 'pendingInvitation'
      | 'missingPolicy'
      | 'missingFields'
      | 'invalidValue'
      | 'conflictingValue'
      | 'serverMismatch'
      | 'contentRestriction'
      | 'unsupportedManagedPolicy'
      | 'invalidSection'
      | 'missingSections'
      | 'sectionsOutsideCatalog'
      | 'missingDirectoryAccount'
      | 'providerUnavailable';
    fields: string[];
  } | null;
}
