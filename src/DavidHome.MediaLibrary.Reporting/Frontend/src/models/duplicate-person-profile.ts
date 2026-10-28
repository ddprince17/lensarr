export interface DuplicatePersonProfile {
  id: string;
  name: string;
  email: string | null;
  providers: string[];
  reportEnabled: boolean;
  libraryAccessConfirmed: boolean;
}
