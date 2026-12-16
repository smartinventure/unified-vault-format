namespace UvfLib.Core.Jwe;

/// <summary>Somebody other than the administrator who can open the vault.</summary>
/// <param name="KeyId">The kid of the recipient.</param>
/// <param name="UserId">The user ID, or null if the kid is not one of ours.</param>
/// <param name="Kind">How the recipient opens the vault.</param>
public sealed record VaultRecipient(string KeyId, string? UserId, VaultRecipientKind Kind);
