using UvfLib.Core.Jwe;

namespace UvfLib.Master.Common
{
    /// <summary>A change of <c>vault.uvf</c>.</summary>
    /// <param name="AdminPassword">The admin password that is valid now.</param>
    /// <param name="Change">Makes the changes; they are saved afterwards.</param>
    /// <param name="NewAdminPassword">The admin password that <paramref name="Change"/> sets, if it does.</param>
    internal sealed record VaultFileEdit(char[] AdminPassword, Action<UvfVaultFile> Change, char[]? NewAdminPassword = null);
}
