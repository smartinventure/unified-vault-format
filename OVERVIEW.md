# Uvf.Net Library Overview

## 1. What it is

A vault is a folder on a local disk or in cloud storage whose files are encrypted one by one, including their names and
the directory structure. To the application, an opened vault looks like a normal file system.

Uvf.Net implements two vault formats:

- the **Unified Vault Format (UVF)**, as specified by the
  [Encryption Alliance](https://github.com/encryption-alliance/unified-vault-format): spec v2 (draft, with name
  shortening) for new vaults, and spec v1 and v2 for reading;
- **Cryptomator** vault format 8, compatible with the Cryptomator app.

This overview describes UVF. For the exact rules, read the specification. UVF vaults created by this library before
version 2.0 used another layout and can no longer be opened.

**Disclaimer:** As noted in the main README, this library was ported from the Java reference implementation with AI
assistance and has had no independent professional audit.

## 2. Keys

1. **`vault.uvf`** is a JWE (JSON serialization, content encryption A256GCM). Its encrypted payload holds the
   **seeds**, 32 random bytes each, and the settings of the vault (file and name format, KDF, name shortening
   threshold). The protected header is authenticated.
2. The payload is encrypted with a content encryption key (CEK) that is new on every save. The CEK is wrapped for every
   recipient:
   - the **administrator**: PBES2-HS512+A256KW (default 210,000 iterations) or scrypt with A256KW;
   - **password users**: PBES2-HS512+A256KW, so their password works in any UVF application;
   - **key-pair users**: ECDH-ES+A256KW on P-384.
3. A seed is identified by the first 4 bytes of `kdf(seed, 32, "seedDigest")`. New files and directories use the
   **latest seed**. A new seed is added by every password change, user removal, key rotation and recovery; old seeds
   stay, so existing files stay readable.
4. All other keys are derived from a seed with **HKDF-SHA512** and a context string: `fileHeader`, `dirHeader` and
   `symlinkHeader` for the headers of the three node types, `siv` and `hmac` (64 bytes each) for names, `rootDirId` for
   the ID of the root directory.
5. **Seed pins**: an application stores the digests of the seeds it has seen, outside the vault. A `vault.uvf` that
   lacks one of them is older or forged and is not opened.

## 3. File content

- Each file starts with a 68-byte header: `uvf`, the spec version, the seed ID, a nonce, and the file's own content key,
  encrypted with AES-256-GCM under the header key of that seed.
- The content follows in blocks of 32,740 bytes, each encrypted with AES-256-GCM and its own nonce to 32,768 bytes on
  disk. The additional data of a block is its number (uint32, big-endian) and the header nonce, so blocks cannot be
  moved within or between files.
- The last block is always shorter than a full one; a file whose length is a multiple of 32,740 bytes ends in an empty
  block. A file that was cut at a block boundary is therefore rejected.

This protects each file's content and integrity. It does not protect the vault as a whole against deleting a file or
putting back an older version of it.

## 4. Names and directories

- Every directory has a random 32-byte **directory ID** (the root's is derived from the initial seed). It is stored in
  `dir.uvf`, encrypted like a file with the `dirHeader` key; the seed in its header is the seed of that directory.
- Names are normalized to NFC and encrypted with **AES-SIV**, keyed by the directory's seed, with the parent's directory
  ID as the only associated data. The same name in two directories gives two different ciphertexts; a name moved to
  another directory doesn't decrypt. Decrypted names are checked strictly.
- The content of a directory is stored in `d/XX/YYYY...`, from the HMAC-SHA256 of its directory ID (truncated to 160
  bits, Base32). The storage layout does not show the directory tree.
- **Name shortening** (spec v2): an encrypted name longer than the vault's threshold (default 220 bytes) is stored as
  `{hash}.shortened.uvf`, with the full encrypted name in a sidecar `{hash}.original.uvf`.

## 5. Vault structure

```
vault.uvf                             keys and settings (JWE)
d/
  BZ/R4VZSS5PEF7TU3PMFIMON5GJRNBDWA/   content of the root directory
    dir.uvf                           root directory ID (recovery copy)
    5TyvCyF255sRtfrIv83ucADQ.uvf      a file
    FHTa55bHsUfVDbEb0gTL9hZ8nho.uvf/  a subdirectory
      dir.uvf                         its directory ID
  FC/ZEL6ZRZYRDTJ4N5ZDAC6RONAI4UYK/   content of that subdirectory
    dir.uvf                           its directory ID (recovery copy)
```

The two `dir.uvf` copies of a directory contain the same ID but are encrypted separately.

## 6. Algorithms

| Purpose | Algorithm |
|---|---|
| `vault.uvf` | JWE with A256GCM; key wrapping PBES2-HS512+A256KW, ECDH-ES+A256KW (P-384), or scrypt + A256KW |
| Keys from seeds | HKDF-SHA512 |
| File content and headers | AES-256-GCM |
| File names | AES-SIV (512-bit key) |
| Directory paths | HMAC-SHA256, truncated to 160 bits, Base32 |
| Long names | SHA-256, truncated to 160 bits, Base32 |
