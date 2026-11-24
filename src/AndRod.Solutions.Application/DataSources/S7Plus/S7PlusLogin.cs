using AndRod.Solutions.Base.Domain.ValueObjects;
using Ardalis.Result;

namespace AndRod.Solutions.Application.DataSources.S7Plus;

/// <summary>Login handling shared by the S7 data source commands.</summary>
/// <remarks>
/// Unlike OPC UA (see <see cref="OpcUa.OpcUaLogin"/>), user name and password are independent: a PLC without user management
/// protects access with a password alone, so a password without a user name is kept.
/// </remarks>
internal static class S7PlusLogin
{
    /// <summary>
    /// The user name and password to store: the trimmed user name (empty for none), and a new password replacing the
    /// stored one, or without one the stored password (none when creating).
    /// </summary>
    /// <param name="existingPassword">The stored password when editing; <c>null</c> when creating.</param>
    public static Result<(string UserName, Secret Password)> Resolve(
        string? userName,
        string? newPassword,
        Secret? existingPassword
    )
    {
        string user = userName?.Trim() ?? "";

        if (string.IsNullOrEmpty(newPassword))
        {
            return (user, existingPassword ?? Secret.Empty);
        }

        Result<Secret> password = Secret.Create(newPassword);

        return password.IsSuccess ? (user, password.Value) : Result.Invalid(password.ValidationErrors);
    }
}
