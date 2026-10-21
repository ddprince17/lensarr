/** A bounded server page; exact totals are deliberately not required. */
export interface CursorPage<T> {
  items: T[];
  hasMore: boolean;
  nextCursor: string | null;
  pageSize: number;
}
