export interface ProtectionForm {
  id: string;
  name: string;
  expiresAt: string;
  mode: 'item' | 'rule' | 'ai';
}
