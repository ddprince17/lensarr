export interface PublicKeepBulkResult {
  items: {
    position: number;
    status: 'pending' | 'accepted' | 'declined' | 'reviewRequired';
    createdAt: string;
    alreadySubmitted: boolean;
  }[];
  requestedCount: number;
  createdCount: number;
  unchangedCount: number;
}
