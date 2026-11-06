export interface Session {
  authenticated: boolean;
  setupRequired: boolean;
  username: string;
  role: 'admin' | 'viewer';
  personId: string | null;
  personLinkPending: boolean;
  csrf: string;
  demo: boolean;
}
