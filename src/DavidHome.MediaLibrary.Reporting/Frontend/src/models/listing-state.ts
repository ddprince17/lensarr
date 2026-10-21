export interface ListingState<T> {
  items: T[];
  page: number;
  pageSize: number;
  hasMore: boolean;
  loading: boolean;
  error: string;
}
