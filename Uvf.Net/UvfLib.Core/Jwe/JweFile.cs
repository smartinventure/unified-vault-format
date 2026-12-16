using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <summary>
/// vault.uvf as a container: JWE JSON Serialization (RFC 7516, section 7.2.1) with AES-256-GCM. The protected header is
/// authenticated exactly as it was read. Not authenticated, and ignored, is the shared unprotected header.
/// </summary>
public sealed class JweFile
{
    /// <summary>Length of the content encryption key in bytes.</summary>
    public const int ContentKeyLength = 32;

    /// <summary>
    /// Highest number of recipients. Everybody who can open a file can add more, and wrapping the key for 10,000 public
    /// keys takes half a minute on an RK3588.
    /// </summary>
    public const int MaxRecipients = 1_000;

    private const int InitializationVectorLength = 12;
    private const int TagLength = 16;
    private const string FileDescription = "vault file";
    private const string ProtectedMember = "protected";
    private const string UnprotectedMember = "unprotected";
    private const string RecipientsMember = "recipients";
    private const string HeaderMember = "header";
    private const string EncryptedKeyMember = "encrypted_key";
    private const string AdditionalDataMember = "aad";
    private const string InitializationVectorMember = "iv";
    private const string CiphertextMember = "ciphertext";
    private const string TagMember = "tag";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _encodedHeader;
    private readonly JsonObject _header;
    private readonly byte[] _initializationVector;
    private readonly byte[] _ciphertext;
    private readonly byte[] _tag;

    private JweFile(
        string encodedHeader,
        IReadOnlyList<JweRecipientEntry> recipients,
        byte[] initializationVector,
        byte[] ciphertext,
        byte[] tag)
    {
        _encodedHeader = encodedHeader;
        _header = StrictJson.ParsePublicObject(JsonMembers.DecodeBytes(encodedHeader, ProtectedMember), "protected header");
        Recipients = recipients;
        _initializationVector = initializationVector;
        _ciphertext = ciphertext;
        _tag = tag;
    }

    /// <summary>A copy of the protected header. <see cref="Parse"/> doesn't check its content.</summary>
    public JsonObject ProtectedHeader => _header.DeepClone().AsObject();

    /// <summary>The spec version in the protected header.</summary>
    /// <exception cref="InvalidVaultFileException">The protected header does not conform to the specification.</exception>
    public int SpecVersion => UvfProtectedHeader.Validate(_header);

    /// <summary>The recipients in the order of the file.</summary>
    public IReadOnlyList<JweRecipientEntry> Recipients { get; }

    /// <summary>Reads the container without decrypting anything.</summary>
    /// <exception cref="InvalidVaultFileException">The text is not a JWE in JSON serialization.</exception>
    public static JweFile Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonObject file = StrictJson.ParsePublicObject(Encode(json), FileDescription);

        // Would have to be authenticated too (RFC 7516, section 5.1, step 14). The UVF specification doesn't use it.
        if (file.ContainsKey(AdditionalDataMember))
        {
            throw new InvalidVaultFileException($"The vault file contains '{AdditionalDataMember}', which is not supported.");
        }

        if (file.ContainsKey(UnprotectedMember))
        {
            _ = JsonMembers.GetObject(file, UnprotectedMember);
        }

        return new JweFile(
            JsonMembers.GetString(file, ProtectedMember),
            ReadRecipients(file),
            ReadFixedLength(file, InitializationVectorMember, InitializationVectorLength),
            JsonMembers.GetBytes(file, CiphertextMember),
            ReadFixedLength(file, TagMember, TagLength));
    }

    /// <summary>Encrypts a payload with a fresh iv. The caller wipes <paramref name="payload"/> and <paramref name="cek"/>.</summary>
    /// <param name="protectedHeader">The protected header, see <see cref="UvfProtectedHeader.Create"/>.</param>
    /// <param name="payload">The payload as UTF-8 JSON.</param>
    /// <param name="cek">A content encryption key that was generated for this one call.</param>
    /// <param name="recipients">The recipients for whom <paramref name="cek"/> was wrapped.</param>
    /// <exception cref="InvalidVaultFileException">The protected header does not conform to the specification.</exception>
    public static JweFile Encrypt(
        JsonObject protectedHeader,
        byte[] payload,
        ReadOnlySpan<byte> cek,
        IReadOnlyList<JweRecipientEntry> recipients)
    {
        ArgumentNullException.ThrowIfNull(protectedHeader);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(recipients);
        EnsureContentKeyLength(cek);
        if (recipients.Count == 0)
        {
            throw new ArgumentException("A vault file has at least one recipient.", nameof(recipients));
        }

        UvfProtectedHeader.Validate(protectedHeader);
        string encodedHeader = Base64Url.Encode(Encoding.UTF8.GetBytes(protectedHeader.ToJsonString()));
        byte[] initializationVector = RandomNumberGenerator.GetBytes(InitializationVectorLength);
        byte[] ciphertext = new byte[payload.Length];
        byte[] tag = new byte[TagLength];
        using (var gcm = new AesGcm(cek, TagLength))
        {
            gcm.Encrypt(initializationVector, payload, ciphertext, tag, AdditionalData(encodedHeader));
        }

        return new JweFile(encodedHeader, recipients.ToArray(), initializationVector, ciphertext, tag);
    }

    /// <summary>Decrypts the payload if the protected header conforms to the specification. The caller wipes the result.</summary>
    /// <exception cref="InvalidVaultFileException">The header is invalid, or the file was changed after it was written.</exception>
    public byte[] Decrypt(ReadOnlySpan<byte> cek)
    {
        EnsureContentKeyLength(cek);
        UvfProtectedHeader.Validate(_header);
        byte[] payload = new byte[_ciphertext.Length];
        try
        {
            using var gcm = new AesGcm(cek, TagLength);
            gcm.Decrypt(_initializationVector, _ciphertext, _tag, payload, AdditionalData(_encodedHeader));
            return payload;
        }
        catch (CryptographicException)
        {
            ZeroingOperations.ZeroMemory(payload);
            throw new InvalidVaultFileException("The integrity check of the vault file failed.");
        }
    }

    /// <summary>The file as JSON text, with the protected header exactly as it was read.</summary>
    public string Serialize()
    {
        var recipients = new JsonArray();
        foreach (JweRecipientEntry recipient in Recipients)
        {
            var entry = new JsonObject { [HeaderMember] = recipient.Header };
            byte[] encryptedKey = recipient.EncryptedKey;
            if (encryptedKey.Length > 0)
            {
                entry[EncryptedKeyMember] = Base64Url.Encode(encryptedKey);
            }

            recipients.Add((JsonNode)entry);
        }

        return new JsonObject
        {
            [ProtectedMember] = _encodedHeader,
            [RecipientsMember] = recipients,
            [InitializationVectorMember] = Base64Url.Encode(_initializationVector),
            [CiphertextMember] = Base64Url.Encode(_ciphertext),
            [TagMember] = Base64Url.Encode(_tag),
        }.ToJsonString();
    }

    private static JweRecipientEntry[] ReadRecipients(JsonObject file)
    {
        if (file[RecipientsMember] is not JsonArray { Count: > 0 } recipients)
        {
            throw new InvalidVaultFileException($"'{RecipientsMember}' is missing or empty.");
        }

        return recipients.Count <= MaxRecipients
            ? recipients.Select(ReadRecipient).ToArray()
            : throw new InvalidVaultFileException($"The vault file has more than {MaxRecipients} recipients.");
    }

    private static JweRecipientEntry ReadRecipient(JsonNode? node)
    {
        if (node is not JsonObject recipient)
        {
            throw new InvalidVaultFileException("A recipient is not a JSON object.");
        }

        // RFC 7516, section 7.2.1: the member is absent if the algorithm has no encrypted key.
        byte[] encryptedKey = recipient.ContainsKey(EncryptedKeyMember)
            ? JsonMembers.GetBytes(recipient, EncryptedKeyMember)
            : Array.Empty<byte>();
        return new JweRecipientEntry(JsonMembers.GetObject(recipient, HeaderMember), encryptedKey);
    }

    private static byte[] ReadFixedLength(JsonObject file, string name, int length)
    {
        byte[] value = JsonMembers.GetBytes(file, name);
        return value.Length == length
            ? value
            : throw new InvalidVaultFileException($"'{name}' does not have {length} bytes.");
    }

    private static byte[] Encode(string json)
    {
        try
        {
            return StrictUtf8.GetBytes(json);
        }
        catch (EncoderFallbackException)
        {
            throw new InvalidVaultFileException("The vault file is not valid Unicode.");
        }
    }

    private static byte[] AdditionalData(string encodedHeader) => Encoding.ASCII.GetBytes(encodedHeader);

    private static void EnsureContentKeyLength(ReadOnlySpan<byte> cek)
    {
        if (cek.Length != ContentKeyLength)
        {
            throw new ArgumentException($"The content encryption key has {ContentKeyLength} bytes.", nameof(cek));
        }
    }
}
