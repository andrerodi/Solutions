using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.ValueObjects;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Base.Tests.DependencyInjection;

public sealed class DITests : IDisposable
{
    private readonly ServiceProvider _provider = new ServiceCollection()
        .AddBase()
        .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

    public void Dispose() => _provider.Dispose();

    [Fact]
    public void AddBase_RegistersPasswordHasherAsSingleton()
    {
        IPasswordHasher first = _provider.GetRequiredService<IPasswordHasher>();

        Assert.IsType<Argon2PasswordHasher>(first);
        Assert.Same(first, _provider.GetRequiredService<IPasswordHasher>());
    }

    [Fact]
    public void AddBase_RegistersInternalBaseValidators()
    {
        using IServiceScope scope = _provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<IValidator<IEntity>>());
        Assert.NotNull(scope.ServiceProvider.GetService<IValidator<IAggregateRoot>>());
    }
}
