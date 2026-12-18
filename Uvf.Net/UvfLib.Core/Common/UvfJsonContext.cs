using System.Collections.Generic;
using System.Text.Json.Serialization;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;

namespace UvfLib.Core.Common
{
    /// <summary>
    /// JSON serialization context for AOT-compatible JSON operations in UVF.
    /// This source generator eliminates reflection-based serialization warnings (IL3050, IL2026).
    /// </summary>
    [JsonSerializable(typeof(UvfPayload))] // Encrypted payload of vault.uvf, spec versions 1 and 2
    [JsonSerializable(typeof(RecipientDetails))]
    [JsonSerializable(typeof(KeyDerivationParameters))]
    [JsonSerializable(typeof(MasterkeyFile))]
    [JsonSerializable(typeof(CryptomatorVaultConfig))] // For Cryptomator vault.cryptomator JWT payload
    [JsonSerializable(typeof(CryptomatorMasterkeyFile))] // For Cryptomator masterkey.cryptomator file
    [JsonSerializable(typeof(Dictionary<string, string>))] // For properties
    [JsonSerializable(typeof(System.Text.Json.JsonElement))] // For parsing existing JSON in AOT
    public partial class UvfJsonContext : JsonSerializerContext
    {
    }
} 