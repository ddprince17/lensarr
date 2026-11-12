namespace DavidHome.Lensarr.Operations;

/// <summary>Applies supported routing conventions only to explicitly public startup actions.</summary>
internal sealed class StartupEndpointConventionBuilder(IEndpointConventionBuilder endpoints) : IEndpointConventionBuilder
{
    /// <inheritdoc />
    public void Add(Action<EndpointBuilder> convention)
    {
        endpoints.Add(endpoint =>
        {
            if (endpoint.Metadata.OfType<StartupPublicAttribute>().Any())
            {
                convention(endpoint);
            }
        });
    }
}
