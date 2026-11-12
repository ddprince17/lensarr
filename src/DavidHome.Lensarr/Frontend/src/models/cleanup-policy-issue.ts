import type { MediaScopeKind } from './media-scope-kind';
export interface CleanupPolicyIssue {
  code: string;
  message: string;
  scopeKey: string;
  kind: MediaScopeKind;
  title: string;
}
