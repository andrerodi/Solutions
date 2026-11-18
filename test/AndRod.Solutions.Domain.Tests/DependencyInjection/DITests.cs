using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DependencyInjection;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Domain.Tests.DependencyInjection;

public class DITests
{
    [Fact]
    public void AddDomainServices_ResolvesOpcUaEndpointSourceValidator()
    {
        using ServiceProvider provider = new ServiceCollection()
            .AddBase()
            .AddDomainServices()
            .BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<IValidator<OpcUaDataSource>>());
    }
}
