using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets;

/// <summary>The steps every create and update data target command takes, whatever the kind of target.</summary>
internal static class DataTargetCommands
{
    /// <summary>Creates a data target named <paramref name="name"/>, if the name is free and the target valid.</summary>
    /// <param name="create">Creates the target; called once the name is known to be free.</param>
    public static async Task<Result<DataTargetId>> CreateAsync<TTarget>(
        this IAppDbContext db,
        IValidator<TTarget> validator,
        string name,
        Func<TTarget> create,
        CancellationToken cancellationToken
    )
        where TTarget : DataTarget
    {
        if (await NameTakenAsync(db, name, except: null, cancellationToken))
        {
            return Result.Conflict(DataTargetRules.NameConflictMessage(name));
        }

        TTarget target = create();
        ValidationResult validation = await validator.ValidateAsync(target, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        db.DataTargets.Add(target);
        Result saved = await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(db, name, except: null, ct),
            DataTargetRules.NameConflictMessage(name),
            cancellationToken
        );

        return saved.IsSuccess ? target.Id : saved;
    }

    /// <summary>
    /// Renames and reconfigures the data target <paramref name="id"/>, if it still has
    /// <paramref name="version"/>, the name is free and the changed target valid.
    /// </summary>
    /// <param name="kind">The kind of target, for the message if it does not exist, e.g. <c>MQTT</c>.</param>
    /// <param name="reconfigure">Changes everything but the name.</param>
    public static async Task<Result> UpdateAsync<TTarget>(
        this IAppDbContext db,
        IValidator<TTarget> validator,
        DataTargetId id,
        long version,
        string kind,
        string name,
        Action<TTarget> reconfigure,
        CancellationToken cancellationToken
    )
        where TTarget : DataTarget
    {
        TTarget? target = await db
            .DataTargets.OfType<TTarget>()
            .SingleOrDefaultAsync(t => t.Id == id, cancellationToken);

        if (target is null)
        {
            return Result.NotFound($"{kind} data target '{id}' does not exist.");
        }

        if (await NameTakenAsync(db, name, except: id, cancellationToken))
        {
            return Result.Conflict(DataTargetRules.NameConflictMessage(name));
        }

        db.ExpectVersion(target, version);
        target.Rename(name);
        reconfigure(target);

        ValidationResult validation = await validator.ValidateAsync(target, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        return await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(db, name, except: id, ct),
            DataTargetRules.NameConflictMessage(name),
            cancellationToken
        );
    }

    /// <summary>Whether a data target other than <paramref name="except"/> is named <paramref name="name"/>.</summary>
    private static Task<bool> NameTakenAsync(
        IAppDbContext db,
        string name,
        DataTargetId? except,
        CancellationToken cancellationToken
    ) =>
        except is { } id
            ? db.DataTargets.AnyAsync(t => t.Name == name && t.Id != id, cancellationToken)
            : db.DataTargets.AnyAsync(t => t.Name == name, cancellationToken);
}
