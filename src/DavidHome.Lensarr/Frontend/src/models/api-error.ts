/** Safe application errors and ASP.NET Core problem details. */
export interface ApiError {
  code?: string;
  error?: string;
  detail?: string;
  title?: string;
}
