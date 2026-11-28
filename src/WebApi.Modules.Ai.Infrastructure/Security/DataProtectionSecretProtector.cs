using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using soft.square.net.WebApi.Modules.Ai.UseCases;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Security;

/// <summary>
/// API keys encrypted with the host's ASP.NET Data Protection, under the purpose
/// <c>soft.square.net.Ai.ProviderSecrets.v1</c> and the tenant id, so a key moved to another tenant's row cannot be read.
/// <para>Every replica of the Ai pool must share one key ring (persisted and protected by the deployment); otherwise
/// keys saved on one replica cannot be read on another, and a restart with an ephemeral ring loses them all (the
/// tenant then sets the key again: <see cref="Unprotect"/> returns null, never throws).</para>
/// </summary>
public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    public const string Purpose = "soft.square.net.Ai.ProviderSecrets.v1";

    public string Protect(string tenantId, string secret) => Protector(tenantId).Protect(secret);

    public string? Unprotect(string tenantId, string protectedSecret)
    {
        try { return Protector(tenantId).Unprotect(protectedSecret); }
        catch (CryptographicException) { return null; }
    }

    private IDataProtector Protector(string tenantId) => provider.CreateProtector(Purpose, tenantId);
}
