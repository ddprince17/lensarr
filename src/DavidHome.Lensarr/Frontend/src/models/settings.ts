export interface Settings {
  syncMinutes: number;
  minimumPlaySeconds: number;
  noticeDays: number;
  applicationUrl: string;
  applicationUrlManaged: boolean;
  requireNotices: boolean;
  aiEnabled: boolean;
  aiModel: string;
  aiKey?: string;
  hasAiKey?: boolean;
  smtp: {
    host: string;
    port: number;
    security: string;
    allowSelfSignedCertificates: boolean;
    username: string;
    password?: string;
    hasPassword?: boolean;
    fromAddress: string;
    fromName: string;
  };
}
