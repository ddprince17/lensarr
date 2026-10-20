/** Safe application errors and ASP.NET Core problem details. */
export interface ApiError {
  error?: string;
  detail?: string;
  title?: string;
}
