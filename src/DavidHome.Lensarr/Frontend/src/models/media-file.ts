export interface MediaFile {
  path: string;
  mediaId?: string | null;
  partId?: string | null;
  sizeBytes: number | null;
}
