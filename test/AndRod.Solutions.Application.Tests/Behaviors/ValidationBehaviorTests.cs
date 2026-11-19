using AndRod.Solutions.Application.Behaviors;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.Tests.Behaviors;

public class ValidationBehaviorTests
{
    public sealed record Ping(string Text) : ICommand<Result>, ICommand<Result<int>>, ICommand<string>;

    private static readonly InlineValidator<Ping> NotEmpty = CreateValidator();

    private static InlineValidator<Ping> CreateValidator()
    {
        InlineValidator<Ping> validator = new();
        validator.RuleFor(x => x.Text).NotEmpty().WithMessage("Text is required.");
        return validator;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NoValidators_CallsNext()
    {
        ValidationBehavior<Ping, Result> behavior = new([]);

        Result result = await behavior.Handle(new(""), (_, _) => new(Result.Success()), Ct);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task ValidMessage_CallsNext()
    {
        ValidationBehavior<Ping, Result<int>> behavior = new([NotEmpty]);

        Result<int> result = await behavior.Handle(new("hi"), (_, _) => new(Result.Success(42)), Ct);

        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task InvalidMessage_WithResultResponse_ReturnsInvalid()
    {
        ValidationBehavior<Ping, Result> behavior = new([NotEmpty]);

        Result result = await behavior.Handle(new(""), (_, _) => throw new InvalidOperationException(), Ct);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Equal("Text is required.", Assert.Single(result.ValidationErrors).ErrorMessage);
    }

    [Fact]
    public async Task InvalidMessage_WithGenericResultResponse_ReturnsInvalid()
    {
        ValidationBehavior<Ping, Result<int>> behavior = new([NotEmpty]);

        Result<int> result = await behavior.Handle(new(""), (_, _) => throw new InvalidOperationException(), Ct);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Equal("Text is required.", Assert.Single(result.ValidationErrors).ErrorMessage);
    }

    [Fact]
    public async Task InvalidMessage_WithOtherResponse_Throws()
    {
        ValidationBehavior<Ping, string> behavior = new([NotEmpty]);

        await Assert.ThrowsAsync<ValidationException>(async () =>
            await behavior.Handle(new(""), (_, _) => new("unreachable"), Ct)
        );
    }
}
