export interface Community {
  connectionId: string;
  invitations: number | null;
  acceptedInvitations: number | null;
  pendingInvitations: number | null;
  expiredInvitations: number | null;
  members: number | null;
  expiringMembers: number | null;
  observedAt: string;
}
