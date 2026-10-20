export interface LocalAccount {
  id: string;
  username: string;
  role: string;
  personId: string | null;
  disabled: boolean;
  password?: string;
}
