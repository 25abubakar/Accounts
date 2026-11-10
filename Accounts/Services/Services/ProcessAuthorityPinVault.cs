using Microsoft.AspNetCore.DataProtection;

namespace Accounts.Services.Services;

public sealed class ProcessAuthorityPinVault(IDataProtectionProvider dataProtectionProvider)
{
    private const string ProtectorPurpose = "Accounts.ProcessActionAuthority.Pin.v1";

    public string Protect(string pin) =>
        dataProtectionProvider.CreateProtector(ProtectorPurpose).Protect(pin);

    public bool TryUnprotect(string? protectedPayload, out string pin)
    {
        pin = string.Empty;
        if (string.IsNullOrWhiteSpace(protectedPayload)) return false;
        try
        {
            pin = dataProtectionProvider.CreateProtector(ProtectorPurpose).Unprotect(protectedPayload);
            return !string.IsNullOrWhiteSpace(pin);
        }
        catch
        {
            return false;
        }
    }
}
