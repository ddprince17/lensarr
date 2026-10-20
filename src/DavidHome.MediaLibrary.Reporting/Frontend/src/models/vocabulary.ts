export interface Vocabulary {
  genres: string[];
  tags: string[];
  collections: string[];
  ratings: string[];
  libraryIds: string[];
  libraryNames?: Record<string, string>;
}
