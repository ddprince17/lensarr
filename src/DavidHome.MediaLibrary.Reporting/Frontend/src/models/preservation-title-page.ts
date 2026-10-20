import type { PreservationTitle } from './preservation-title';

export interface PreservationTitlePage {
  items: PreservationTitle[];
  total: number;
  catalogTotal: number;
  page: number;
  pageSize: number;
}
