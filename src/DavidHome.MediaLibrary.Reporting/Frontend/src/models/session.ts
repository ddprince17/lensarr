export interface Session {
  authenticated: boolean;
  setupRequired: boolean;
  username: string;
  role: 'admin' | 'viewer';
  personId: string | null;
  csrf: string;
  demo: boolean;
}
