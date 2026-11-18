export interface NoticePreparationProblem {
  kind: 'recipientReview' | 'recipientBlocked' | 'preparationConflict';
  reason: string;
  personId: string | null;
  action: string;
}
