import type { LibraryAccessReason } from './library-access-reason';
export interface AccessLibrary {
  id: string;
  connectionId: string;
  connectionName: string;
  provider: 'plex' | 'jellyfin';
  name: string;
  selectable: boolean;
  disabledReason: LibraryAccessReason | null;
}
