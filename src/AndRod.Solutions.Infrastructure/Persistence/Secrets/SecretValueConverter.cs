using Microsoft.AspNetCore.DataProtection;
using Secret = AndRod.Solutions.Base.Domain.ValueObjects.Secret;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AndRod.Solutions.Infrastructure.Persistence.Secrets;

/// <summary>
/// Encrypts a <see cref="Secret"/> with ASP.NET Core Data Protection before it is written and decrypts it
/// when it is read. <see cref="Secret.Empty"/> is stored as an empty string without encryption, so
/// "no secret" stays readable even if the key ring is unavailable.
/// </summary>
/// <remarks>
/// Reading a value that was encrypted with a key that is no longer in the key ring throws a
/// <see cref="System.Security.Cryptography.CryptographicException"/>: losing the key ring means losing
/// every stored secret.
/// </remarks>
internal sealed class SecretValueConverter(IDataProtector protector)
    : ValueConverter<Secret, string>(
        secret => secret.IsEmpty ? string.Empty : protector.Protect(secret.Value),
        stored => stored.Length == 0 ? Secret.Empty : Secret.Rehydrate(protector.Unprotect(stored))
    )
{
    /// <summary>
    /// Data Protection purpose string. Changing it makes all stored secrets unreadable.
    /// </summary>
    internal const string PURPOSE = "AndRod.Solutions.Infrastructure.Secrets.v1";
}
