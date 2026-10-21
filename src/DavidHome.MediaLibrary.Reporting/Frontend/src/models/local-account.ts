export interface LocalAccount {
  id: string;
  username: string;
  role: string;
  personName?: string | null;
  personId: string | null;
  disabled: boolean;
  password?: string;
}
