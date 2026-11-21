using System.Security.Cryptography;
using System.Text;
using Autofiler.Core.Models;

namespace Autofiler.Core.Storage;

public sealed class CredentialStore
{
    private readonly AutofilerDatabase _db;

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
        var encrypted = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        var b64 = Convert.ToBase64String(encrypted);
        _db.SaveCredential(provider.ToString(), b64);
    }

    public string? GetApiKey(AiProviderType provider)
    {
        var b64 = _db.GetCredential(provider.ToString());
        if (string.IsNullOrWhiteSpace(b64))
            return null;

        try
        {
            var encrypted = Convert.FromBase64String(b64);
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
