namespace DavidHome.Lensarr.Operations;

/// <summary>Marks database-free anonymous endpoints that bypass cookie validation.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class StartupPublicAttribute : Attribute;
