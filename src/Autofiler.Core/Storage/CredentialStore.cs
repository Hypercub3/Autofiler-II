using System.Security.Cryptography;
using System.Text;
using Autofiler.Core.Models;

namespace Autofiler.Core.Storage;

public sealed class CredentialStore
{
    public const string PortableKeyPrefix = "portable-v1:";

    private readonly AutofilerDatabase _db;

    public bool IsPortableMode => _db.IsPortableMode;

    public CredentialStore(AutofilerDatabase db)
    {
        _db = db;
    }

    public void SetApiKey(AiProviderType provider, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _db.DeleteCredential(provider.ToString());
            return;
        }

        var plainBytes = Encoding.UTF8.GetBytes(apiKey.Trim());
        if (_db.IsPortableMode)
        {
            var encoded = PortableKeyPrefix + Convert.ToBase64String(plainBytes);
            _db.SaveCredential(provider.ToString(), encoded);
            return;
        }

        var encrypted = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        var b64 = Convert.ToBase64String(encrypted);
        _db.SaveCredential(provider.ToString(), b64);
    }

    public string? GetApiKey(AiProviderType provider)
    {
        var stored = _db.GetCredential(provider.ToString());
        if (string.IsNullOrWhiteSpace(stored))
            return null;

        try
        {
            if (stored.StartsWith(PortableKeyPrefix, StringComparison.Ordinal))
            {
                var payload = stored[PortableKeyPrefix.Length..];
                var portableBytes = Convert.FromBase64String(payload);
                return Encoding.UTF8.GetString(portableBytes);
            }

            var encrypted = Convert.FromBase64String(stored);
            var plainBytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return null;
        }
    }

    public bool HasApiKey(AiProviderType provider) => !string.IsNullOrWhiteSpace(GetApiKey(provider));
}
