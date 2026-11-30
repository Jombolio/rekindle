namespace Rekindle.Core.Services;

/// <summary>
/// Encrypts secrets the server keeps for its users, such as a linked
/// account's access token, so a copy of the database alone doesn't give
/// them away.
/// </summary>
public interface ISecretProtector
{
    string Protect(string secret);

    /// The secret, or null if it can't be decrypted, as when the server's
    /// keys were lost.
    string? Unprotect(string protectedSecret);
}
