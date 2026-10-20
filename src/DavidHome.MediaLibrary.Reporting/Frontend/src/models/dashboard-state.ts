import type { Candidate } from './candidate';
import type { Dashboard } from './dashboard';
export interface DashboardState {
  dashboard: Dashboard | null;
  candidates: Candidate[];
}
