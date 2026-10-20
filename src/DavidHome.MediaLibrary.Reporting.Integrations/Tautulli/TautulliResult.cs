namespace DavidHome.MediaLibrary.Reporting.Integrations.Tautulli;

/// <summary>A Tautulli command result with its status and optional endpoint-specific data.</summary>
internal sealed record TautulliResult<TData>(string Result, TData? Data = default);
