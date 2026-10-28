import type { StorageRoot } from './storage-root';
export interface Connection {
  id: string;
  kind: string;
  name: string;
  baseUrl: string;
  enabled: boolean;
  hasSecret?: boolean;
  secret?: string;
  plexSetupId?: string;
  plexServerId?: string;
  mediaServerConnectionId: string | null;
  serverIdentity?: string | null;
  version?: string | null;
  libraryIds: string[];
  storageRoots: StorageRoot[];
  sharedMediaGroupId?: string | null;
  sharedMediaConnectionIds?: string[];
  historyReliableSince: string | null;
  deletionEnabled: boolean;
  unmonitorBeforeDelete: boolean;
  legacyQueryApiKey: boolean;
  importPlaybackReporting: boolean;
  historyImportDays: number;
  estimateWatchTime: boolean;
  lastSuccessfulSync?: string | null;
  error?: string | null;
  warnings?: string[];
}
