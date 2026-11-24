using AndRod.Solutions.Application.Behaviors;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Tests.Persistence;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Tests.Behaviors;

public sealed class TransactionBehaviorTests : IDisposable
{
    public sealed record Save : ICommand<Result>;

    private readonly SqliteDb _db = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _db.Dispose();

    /// <summary>A handler that saves a new data target, then answers <paramref name="response"/>.</summary>
    private static MessageHandlerDelegate<Save, Result> SavesThen(AppDbContext db, Func<Result> response) =>
        async (_, ct) =>
        {
            db.DataTargets.Add(
                RabbitMqDataTarget.Create(
                    "Broker",
                    RabbitMqDataTargetConfiguration.Create(new Uri("amqp://broker.local"), "plant", "line1")
                )
            );
            await db.SaveChangesAsync(ct);
            return response();
        };

    private int StoredTargets()
    {
        using AppDbContext db = _db.CreateContext();
        return db.DataTargets.Count();
    }

    [Fact]
    public async Task Success_Commits()
    {
        await using AppDbContext db = _db.CreateContext();
        TransactionBehavior<Save, Result> behavior = new(db);

        Result result = await behavior.Handle(new(), SavesThen(db, Result.Success), Ct);

        Assert.True(result.IsSuccess);
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Equal(1, StoredTargets());
    }

    [Fact]
    public async Task FailedResult_RollsBackWhatTheHandlerSaved()
    {
        await using AppDbContext db = _db.CreateContext();
        TransactionBehavior<Save, Result> behavior = new(db);

        Result result = await behavior.Handle(new(), SavesThen(db, () => Result.Conflict("taken")), Ct);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Equal(0, StoredTargets());
    }

    [Fact]
    public async Task Exception_RollsBackWhatTheHandlerSaved()
    {
        await using AppDbContext db = _db.CreateContext();
        TransactionBehavior<Save, Result> behavior = new(db);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await behavior.Handle(new(), SavesThen(db, () => throw new InvalidOperationException()), Ct)
        );

        Assert.Null(db.Database.CurrentTransaction);
        Assert.Equal(0, StoredTargets());
    }

    [Fact]
    public async Task OpenTransaction_IsJoinedNotCommitted()
    {
        await using AppDbContext db = _db.CreateContext();
        TransactionBehavior<Save, Result> behavior = new(db);
        await using var outer = await db.Database.BeginTransactionAsync(Ct);

        await behavior.Handle(new(), SavesThen(db, Result.Success), Ct);

        Assert.Same(outer, db.Database.CurrentTransaction);
        await outer.RollbackAsync(Ct);
        Assert.Equal(0, StoredTargets());
    }
}
