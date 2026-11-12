export interface MediaArtworkCandidate {
  url: string;
  key: string;
  originScopeKey: string;
  kind: string;
  isInherited: boolean;
  assetIdentity: string | null;
}
