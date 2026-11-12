namespace DavidHome.Lensarr.Operations;

/// <summary>Allows an explicitly identity-only endpoint once sign-in preparation completes.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IdentityStartupAccessAttribute : Attribute;
