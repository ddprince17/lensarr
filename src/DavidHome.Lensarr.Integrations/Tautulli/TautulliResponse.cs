namespace DavidHome.Lensarr.Integrations.Tautulli;

/// <summary>The Tautulli API command envelope.</summary>
internal sealed record TautulliResponse<TData>(TautulliResult<TData> Response);
