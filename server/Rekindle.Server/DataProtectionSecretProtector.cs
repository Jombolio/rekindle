using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Rekindle.Core.Services;

namespace Rekindle.Server;

/// <summary>
/// Encrypts users' secrets with ASP.NET Data Protection, whose keys are kept
/// in the server's data folder (see Program.cs), apart from the database.
/// </summary>
public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    // The purpose string separates these from anything else the server might
    // protect later: a value protected for one purpose can't be read for another.
    private readonly IDataProtector _protector = provider.CreateProtector("Rekindle.LinkedAccounts.v1");

    public string Protect(string secret) => _protector.Protect(secret);

    public string? Unprotect(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
