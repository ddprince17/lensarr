import type { PlexServerAddress } from './plex-server-address';

export interface PlexServerChoice {
  id: string;
  name: string;
  connections: PlexServerAddress[];
}
