using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using Vogen;

namespace AndRod.Solutions.Infrastructure.Persistence;

/// <summary>
/// Marker class for Vogen: generates an EF Core value converter (and comparer) for each listed id,
/// plus <c>RegisterAllInVogenEfCoreConverters()</c>, which is called in
/// <see cref="AppDbContext.ConfigureConventions"/>. Add every new strongly typed id here.
/// </summary>
/// <remarks>Must live in a namespace; Vogen 8.0.7 generates invalid code for marker classes in the global namespace.</remarks>
[EfCoreConverter<DataSourceId>]
[EfCoreConverter<DataSourceConfigurationId>]
[EfCoreConverter<DataSourceVariableId>]
[EfCoreConverter<DataTargetId>]
[EfCoreConverter<DataTargetConfigurationId>]
[EfCoreConverter<RouteId>]
[EfCoreConverter<RouteSourceId>]
[EfCoreConverter<RouteTargetId>]
internal sealed partial class VogenEfCoreConverters;
