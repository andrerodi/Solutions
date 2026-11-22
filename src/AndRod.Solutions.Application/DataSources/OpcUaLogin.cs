using AndRod.Solutions.Base.Domain.ValueObjects;
using Ardalis.Result;
using FluentValidation;

namespace AndRod.Solutions.Application.DataSources;

/// <summary>Request rules and login handling shared by the OPC UA data source commands.</summary>
internal static class OpcUaLogin
{
    /// <summary>The user name stored for anonymous access; the empty password is what makes it anonymous.</summary>
    public const string ANONYMOUS_USER_NAME = "anonymous";

    /// <summary>The URL must be an absolute <c>opc.tcp://</c> URL.</summary>
    public static IRuleBuilderOptions<T, string> MustBeOpcTcpUrl<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty()
            .WithMessage("Endpoint URL is required.")
            .Must(url => url is null || TryParseEndpoint(url, out _))
            .WithMessage("Endpoint URL must be an opc.tcp:// URL, e.g. opc.tcp://plc:4840.");

    public static bool TryParseEndpoint(string url, out Uri endpoint) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out endpoint!) && endpoint.Scheme == "opc.tcp";

    /// <summary>
    /// The user name and password to store. An empty <paramref name="userName"/> means anonymous access. Otherwise a
    /// new password replaces the stored one, and without one the stored password is kept.
    /// </summary>
    /// <param name="existingPassword">The stored password when editing; <c>null</c> when creating.</param>
    /// <returns>The login, or <see cref="ResultStatus.Invalid"/> if a user has no password.</returns>
    public static Result<(string UserName, Secret Password)> Resolve(
        string? userName,
        string? newPassword,
        Secret? existingPassword
    )
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            return (ANONYMOUS_USER_NAME, Secret.Empty);
        }

        if (!string.IsNullOrEmpty(newPassword))
        {
            Result<Secret> password = Secret.Create(newPassword);

            return password.IsSuccess
                ? (userName.Trim(), password.Value)
                : Result.Invalid(password.ValidationErrors);
        }

        return existingPassword is { IsEmpty: false }
            ? (userName.Trim(), existingPassword)
            : Result.Invalid(
                new ValidationError(
                    nameof(newPassword),
                    $"A password is required to log in as '{userName.Trim()}'.",
                    null,
                    ValidationSeverity.Error
                )
            );
    }
}
