import type { PlexServerChoice } from './plex-server-choice';

export interface PlexSetupStatus {
  state: 'waiting' | 'ready';
  expiresAt: string;
  servers: PlexServerChoice[];
}
