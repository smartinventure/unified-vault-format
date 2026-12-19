# Unified Vault Format (UVF) Library

## Overview

A **universal implementation of the [Unified Vault Format (UVF)](https://github.com/encryption-alliance/unified-vault-format)** — the next-generation, open vault format developed by the [Encryption Alliance](https://github.com/encryption-alliance) (teams behind Cryptomator and Cyberduck) with full **[Cryptomator](https://cryptomator.org/)** compatibility. It provides secure client-side encryption for files and folders stored locally or in the cloud, kept in a secure "vault" where file contents, file names, and the directory structure are all encrypted before anything touches the storage backend.

The **core is written in C# / .NET** and compiles to a self-contained **native library** (`TitanVault`) that exposes a flat C ABI — so the *same* engine is callable from many languages. This repository ships runnable demos and bindings for **.NET, Python, Node.js, Java, C/C++, Rust, Go, Swift and PHP** (see [`Demo/`](Demo/)).

The library delivers two things:

1. **A native UVF implementation** — the Unified Vault Format as specified in **UVF spec v2 (draft, with name shortening) and spec v1**: new vaults are written as spec v2, vaults of both versions are read. File-name encryption, file-content encryption, file headers, directory metadata, `vault.uvf` with seeds and seed pinning, and multi-user access (password and public-key recipients). UVF vaults created by TitanVault before 2.0 can no longer be opened; see [CHANGELOG.md](CHANGELOG.md).
2. **Cryptomator compatibility** — it also reads and writes classic Cryptomator (vault format v8) vaults. This has been **tested for full round-trip compatibility with Cryptomator**: it unlocks and decrypts vaults created by the Cryptomator app, and vaults *it* creates open and verify correctly **in** the Cryptomator app.

The C# core was **ported from the official Java reference implementation** ([`cryptolib`](https://github.com/cryptomator/cryptolib) / `cryptofs`); its cryptographic behavior is validated against that reference and the published UVF specification — but please read the disclaimer below on **how** that port was produced.

> ### ⚠️ Disclaimer / Warning — please read
>
> **The port from the original Java code to C# was produced with extensive use of AI (large-language-model) assistance.** The result passes an extensive automated test suite and has been reviewed against the Java reference, but it has **not** undergone an independent, professional, human security audit. AI-assisted translation can introduce subtle cryptographic or memory-handling defects that automated tests do not catch.
>
> **Use it entirely at your own discretion and risk.** Do not rely on it to protect sensitive or high-value data without first performing your own thorough review and, ideally, a professional audit. **We accept no liability whatsoever:** under no circumstances shall the authors or contributors be held liable for any damages or losses (financial, data, privacy, health, or otherwise) arising from the use of this software, which is provided "as is", without warranty of any kind.

## Security model & known limitations

UvfLib has had a structured source-level self-review (see [`Audit/`](Audit/)) but **no independent professional audit**.

- **What is protected.** File contents are encrypted with AES-256-GCM per block. Each block is bound to its file and its position, and every UVF file ends in a block shorter than a full one (an empty one if necessary), so a block cannot be reordered, swapped, forged or cut off without the file being rejected (for a Cryptomator vault, see the next point). This gives integrity **per file**. It does not protect the vault as a whole: somebody with write access to the storage can delete a file, put back an older version of a file, or move a whole directory's content back to an older state. File names are encrypted with AES-SIV, bound to their directory.
- **Cryptomator vaults** (format 8) keep Cryptomator's design: the total length of a file is not authenticated, so dropping whole trailing blocks is not detected there.
- **Key material in memory cannot be guaranteed erased.** The library zeroizes keys, passwords, and derived buffers (`CryptographicOperations.ZeroMemory`), but on a managed runtime the garbage collector may copy `byte[]`/`char[]` before they are wiped, and OS swap/hibernation can persist secrets. Treat process memory as a residual risk on a compromised host.

### Seed pins: store them, or an old `vault.uvf` can be brought back

The keys of a UVF vault are derived from *seeds*; a new seed is added by every password change, user removal, key rotation and recovery. Somebody who can write to the storage could put back an older `vault.uvf` — one in which a removed user is still present, or an old password still works. The library detects that only if the application gives it the **seed pins**: the digests of the seeds it saw last time (spec, implementation notes, "Seed Pinning"). **Callers must persist them** — after every load (`VaultManager.SeedDigests`, `titan_vault_get_seed_digests`) and after every change (the edit methods return them) — in a place that nobody with access to the vault's storage can change, and pass them on the next load. An older file then fails with `VaultFileRolledBackException` (C ABI: `TITAN_VAULT_ERROR_VAULT_ROLLED_BACK`). Pins are not secret.

### What a key rotation does not protect

A new seed protects only what is created from then on. Somebody who could open the vault before (a removed user, the holder of an old password) can still read:

- **existing files**, also when they are changed later: a file keeps the key in its header until it is written anew;
- **names of entries in existing directories**, also of entries added later: a directory's names are encrypted with the seed it was created with (spec, security considerations, "Shared vaults and malicious recipients");
- everything they copied while they had access.

To shut somebody out of existing data too, copy it into a new vault.

### Sharing a vault: checking users and removing someone

Every user of a vault can read everything in it, and can write valid files and a valid `vault.uvf` with other UVF applications — for example one with additional users (spec, security considerations, N6). Sharing a vault means trusting every user with its contents. Therefore, administrators should:

- **use user IDs that tell nothing**: the user ID is stored **unencrypted** in `vault.uvf`, so anyone who can read the file (a cloud provider, for example) can read it without a password. Use a random, opaque ID such as a UUID instead of a name or e-mail address, and let the application keep the display name that belongs to it somewhere protected. The examples below use names only to be readable;
- **check the list of users** (`GetVaultUsersAsync`, `titan_vault_get_vault_users`) now and then, and after every change by somebody else. Only the real administrator is listed as `admin`; a recipient without a user ID (added by another application, or whose key ID holds a reserved ID) is listed as `kid:` and its key ID, and so are two recipients with the same user ID — this library never adds the second one, so treat that as suspicious (`VaultRecipient.IsUserIdShared`) — and `titan_vault_remove_user` takes that name. No user ID can be `admin` or start with `kid:`;
- **compare public key fingerprints**: a user reads the fingerprint of the own key (`VaultRecipient.FingerprintOf`, `titan_vault_public_key_fingerprint`) to the administrator over a second channel, who compares it with the one in the list. A replaced key is noticed only this way;
- **when removing someone they don't trust**: remove the user (this adds a seed, like `RotateVaultKeysAsync`), change the admin password, check the list of users again and remove anyone unknown. Store the new seed pins.

### Admin password: routine change or compromised

Users with a password are standard PBES2 recipients, so their passwords work in every UVF application. To keep them when it writes `vault.uvf`, the library stores the key derived from each user's password inside the encrypted payload, readable with the admin password. Consequence: **whoever knew the admin password can have copied these keys, and can open later versions of `vault.uvf` with them** even after the admin password changed.

- `ChangeAdminPasswordAsync` / `ChangeUvfAdminPasswordAsync` (`titan_vault_change_uvf_admin_password`): routine change, all users keep their access.
- `ReplaceCompromisedAdminPasswordAsync` / `ReplaceCompromisedUvfAdminPasswordAsync` (`titan_vault_replace_compromised_uvf_admin_password`): use it when somebody else may know the admin password. It also **removes all password users**; add them again with new passwords. Users with key pairs stay. **Check the list of users afterwards**: whoever knew the password could also have added a key pair of their own, which stays too. Remove every entry you don't know.

### Password users: a fixed `p2s` (deliberate deviation from RFC 7518)

A password user's PBES2 salt (`p2s`) and iteration count (`p2c`) stay the same until that user's password changes; the key wrapped with it (the CEK) is new and random on every save. RFC 7518, section 4.8.1.1, asks for a new `p2s` for every encryption. We deviate knowingly: the administrator writes `vault.uvf` but does not know the users' passwords, so a new salt would need each user to type the password again. The salt still differs between users and vaults, so precomputed attacks across them don't work. We will raise this with the UVF authors.

### Passwords and their cost

- **Use a different password for every vault.** The administrator of a vault can read the keys derived from its users' passwords. With them, a `vault.uvf` can be forged that the same password opens in another vault, by somebody who can write to that vault's storage.
- PBES2-HS512+A256KW: 210,000 iterations by default; 210,000 to 1,000,000 can be chosen when a vault is created. **Other UVF applications that open these vaults must allow 210,000 iterations** — jose-jwt, for example, refuses more than 120,000 by default (its limit is configurable).
- scrypt (admin password only): N from 2^15 (default) to 2^17, r = 8, p = 1.

### Recovery key

A recovery key opens a vault without a password and sets a new admin password (`CreateRecoveryKeyAsync`, `RecoverUvfVaultAsync`; C ABI `titan_vault_create_recovery_key`, `titan_vault_recover_uvf_vault`). For a UVF vault it contains the seeds that exist when it is created. **Every password change, user removal, key rotation and recovery adds a seed, so a printed key is outdated afterwards: create a new one each time.** A recovery with an outdated key stops with `RecoveryKeyOutdatedException` instead of producing a vault in which newer files can't be read. A recovery returns the new key, which replaces the old one. **A recovery removes every user except the administrator**, password users and key pairs alike: add them again afterwards. Recovery keys of UVF vaults created before 2.0 can't be read. `RecoveryKeyDocument.Create` formats a key for printing. A Cryptomator vault's key never changes.

### Several handles on one file

Within one opened vault (one `VaultManager`, or one handle of the C ABI), several handles on the same file see each other's changes:

- every write call is atomic for the other handles; for overlapping bytes the last write wins, byte by byte;
- unflushed data is visible to the other handles at once, like a page cache;
- a listing shows the stored length, so unflushed data is not in it;
- a call can wait for another handle's call on the same file.

Not covered: other processes or computers, a second instance of the same vault in one process, and `MemoryStorage` with two open handles on one file (each handle of that storage has its own copy).

See [`Audit/`](Audit/) for the self-review findings and the remediation log.

## License

This project is licensed under the **GNU Affero General Public License v3.0 (AGPL-3.0)** — see the [LICENSE](LICENSE) file for the full text.

In short: you are free to use, study, modify, and redistribute this software, but if you distribute it or make it available over a network as part of a service, you must release your corresponding source code under the same license.

**Alternative / commercial licenses are available upon request.** If the AGPL-3.0 terms do not fit your use case (for example, embedding the library in a closed-source or proprietary product), please reach out to arrange a commercial license: **info `[at]` smartinventure `[dot]` com** (write the address normally — it is shown this way to deter spam bots: replace `[at]` → `@` and `[dot]` → `.`).

## Getting Started

UvfLib can be consumed two ways — as a managed .NET package, or as the native library from any other language.

### 1. .NET — managed NuGet package (no native dependency)

```xml
<PackageReference Include="UvfLib.Master" Version="2.0.0-beta.2" />
```

`UvfLib.Master` provides the high-level vault API (`VaultManager`) and pulls in `UvfLib.Core` + `UvfLib.Vault`. The examples below use these namespaces:

```csharp
using UvfLib.Core.Jwe;
using UvfLib.Master;
```

Create a vault, use it, and keep the seed pins:

```csharp
using VaultManager vault = await VaultManager.CreateUvfVaultAsync(vaultFolder, adminPassword);
await vault.CreateDirectoryAsync("/notes");
await vault.WriteAllTextAsync("/notes/hello.txt", "Hello, vault");
string text = await vault.ReadAllTextAsync("/notes/hello.txt");
List<string> names = (await vault.ListDirectoryAsync("/notes")).Select(entry => entry.Filename).ToList();
await vault.DeleteFileAsync("/notes/hello.txt");
await vault.DeleteEmptyDirectoryAsync("/notes"); // DirectoryNotEmptyException if anything is left in it

// Store these outside the vault's folder, where nobody who can write there can change them.
return vault.SeedDigests;
```

Open it again with the stored pins:

```csharp
// VaultFileRolledBackException: vault.uvf is older than the one seen last time, or forged.
using VaultManager vault = await VaultManager.LoadUvfVaultAsync(vaultFolder, password, pins: new SeedPins(storedPins));
byte[] content = await vault.ReadAllBytesAsync("/photo.jpg");

// Another application may have added a seed: store the digests again.
return vault.SeedDigests;
```

Share it with a user who has a key pair and one who has a password, and check the key:

```csharp
// Bob creates a key pair, keeps the private key and sends the public key to the admin.
(byte[] bobPublicKey, byte[] bobPrivateKey) = VaultManager.GenerateUserKeyPair("bob's key password".ToCharArray());
string fingerprintBobReads = VaultRecipient.FingerprintOf(bobPublicKey);

IReadOnlyList<byte[]> pins = await VaultManager.AddPublicKeyUserAsync(
    vaultFolder, adminPassword, "bob", bobPublicKey, new SeedPins(storedPins));
pins = await VaultManager.AddUserToVaultAsync(
    vaultFolder, adminPassword, "carol", "carol's password".ToCharArray(), new SeedPins(pins));

// Bob reads his fingerprint to the admin over the phone, and the admin compares it with the list.
IReadOnlyList<VaultRecipient> users = await VaultManager.GetVaultUsersAsync(vaultFolder, adminPassword, new SeedPins(pins));
if (!users.Any(user => user.UserId == "bob" && user.Fingerprint == fingerprintBobReads))
{
    throw new InvalidOperationException("Bob's key in the vault is not the one Bob has.");
}
```

Remove a user you no longer trust:

```csharp
// Removing a user adds a seed: files created from now on can't be read with the old keys.
IReadOnlyList<byte[]> pins = await VaultManager.RemoveUserFromVaultAsync(
    vaultFolder, adminPassword, "carol", new SeedPins(storedPins));

// If Carol may know the admin password, use ReplaceCompromisedUvfAdminPasswordAsync instead.
pins = await VaultManager.ChangeUvfAdminPasswordAsync(vaultFolder, adminPassword, newAdminPassword, new SeedPins(pins));

// Check that nobody else is in the list now.
IReadOnlyList<VaultRecipient> users = await VaultManager.GetVaultUsersAsync(vaultFolder, newAdminPassword, new SeedPins(pins));
```

Print a recovery key (create a new one after every change above):

```csharp
using VaultManager vault = await VaultManager.LoadUvfVaultAsync(vaultFolder, adminPassword, pins: new SeedPins(storedPins));
string recoveryKey = await vault.CreateRecoveryKeyAsync(adminPassword);
return RecoveryKeyDocument.Create("Photos", recoveryKey, DateTimeOffset.Now);
```

A Cryptomator vault works the same way, without pins and users:

```csharp
using VaultManager vault = await VaultManager.CreateCryptomatorVaultAsync(vaultFolder, password);
await vault.WriteAllTextAsync("/hello.txt", "Hello, Cryptomator");
```

These examples are compiled and run by the test project (`ReadmeExamplesTests`). Creating, loading and recovering also have overloads for any `StorageLib` storage (`IStorage`), and an opened vault is itself an `IStreamStorage`.

### 2. Any other language — the native library

The core also compiles to a self-contained **Native-AOT** shared library (`TitanVault.dll` / `.so` / `.dylib`) exposing a flat **C ABI**, so it works from any language with FFI. The quickest way to see this is the runnable demos below; the contract and conventions are documented under [Native library & C ABI](#native-library--c-abi).

### Runnable examples — [`Demo/`](Demo/)

Each demo exercises the **full API for both UVF and Cryptomator** — files, directories, streaming, persistence, key rotation, password + public-key multi-user, and maintenance — then unlocks a real Cryptomator vault (proving interop) and runs a throughput benchmark. See [`Demo/README.md`](Demo/README.md) for the shared command-line switches.

| Demo | Uses |
|------|------|
| [`Demo/DotNet`](Demo/DotNet)  | C# with the managed `UvfLib` package (no native DLL) |
| [`Demo/NodeJs`](Demo/NodeJs)  | native `TitanVault` via [`koffi`](https://koffi.dev) — the reference demo |
| [`Demo/Python`](Demo/Python)  | native `TitanVault` via `ctypes` (stdlib) |
| [`Demo/Java`](Demo/Java)      | native `TitanVault` via [JNA](https://github.com/java-native-access/jna) |
| [`Demo/Cpp`](Demo/Cpp)        | native `TitanVault` via `LoadLibrary`/`dlopen` (runtime) |
| [`Demo/Rust`](Demo/Rust)      | native `TitanVault` via [`libloading`](https://crates.io/crates/libloading) |
| [`Demo/Go`](Demo/Go)          | native `TitanVault` via [`purego`](https://github.com/ebitengine/purego) (no cgo) |
| [`Demo/Swift`](Demo/Swift)    | native `TitanVault` via a C module map + `dlopen` |
| [`Demo/Php`](Demo/Php)        | native `TitanVault` via PHP `FFI` |

#### Getting the native library (for the non-.NET demos)

The non-.NET demos need the `TitanVault` shared library. Two ways to get it:

- **Download a prebuilt binary** from the [**Releases**](https://github.com/smartinventure/unified-vault-format/releases) page: each release attaches a `TitanVault-<rid>.zip` for every platform — `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`. Unzip to get `TitanVault.dll` (Windows) / `libTitanVault.so` (Linux) / `libTitanVault.dylib` (macOS), then drop it next to the demo (it is auto-discovered there) or point at it with `--lib <path>`.
- **Build it yourself:** `BuildScripts/build.ps1 -Task aot` (Windows) or `BuildScripts/build.sh --task aot` (Linux/macOS) → written to `Dist/Native/<rid>/`. Needs a C toolchain (Linux: `clang` + `zlib1g-dev`; Windows: VS Build Tools, "Desktop development with C++"). See [`BuildScripts/README.md`](BuildScripts/README.md).

## Architecture

| Layer | Where | What |
|---|---|---|
| Format primitives | `UvfLib.Core/Uvf` | constants of the spec, HKDF-SHA512 subkeys, seed IDs, block layout, name normalization and shortening |
| `vault.uvf` | `UvfLib.Core/Jwe` | the JWE container, payload, recipients (PBES2, ECDH-ES on P-384, scrypt admin), seed pins, editing |
| Recovery keys | `UvfLib.Core/Recovery` | UVF and Cryptomator recovery words |
| Cryptomator | `UvfLib.Core/CryptomatorV8` | vault format 8 |
| Streams | `UvfLib.Vault`, `UvfLib.Core/Common` | file headers and block-wise encrypted streams for both formats |
| Vault on a storage | `UvfLib.Master` | `VaultManager`, the storage decorators (names, directories, handles), the C ABI exports |

A UVF vault folder contains `vault.uvf` (the keys, encrypted for each user) and `d/`, where every directory has its own folder named after a hash of its ID, with encrypted files, a `dir.uvf` per subdirectory, and for long names a shortened entry. See [OVERVIEW.md](OVERVIEW.md) and the [specification](https://github.com/encryption-alliance/unified-vault-format).

## Building & Repository Layout

The repository is intentionally layered so that the cryptographic library has **no external dependencies** and can be built and audited on its own:

| Project | Role | External dependency |
|---------|------|---------------------|
| `UvfLib.Core` | Cryptographic core (UVF spec v1/v2 + Cryptomator v8) | **None** (BouncyCastle/System.* NuGet only) |
| `UvfLib.Vault` | Vault streams & file-header orchestration | **None** (depends only on `UvfLib.Core`) |
| `UvfLib.Master` | Optional high-level + Native-AOT facade (`TitanVault`) | **StorageLib** (`SmartInVenture.StorageLib`, separate MIT library) |
| [`Demo/`](Demo) (.NET, Python, Node.js, Java, C/C++, Rust, Go, Swift, PHP) | Runnable usage examples | `.NET` via the NuGet package; others via the native `TitanVault` C ABI |
| `UvfLib.Tests` | Test suite | references all of the above |

**The AGPL deliverable is `UvfLib.Core` + `UvfLib.Vault`.** They build cleanly with nothing beyond public NuGet packages:

```powershell
dotnet build Uvf.Net/UvfLib.Core/UvfLib.Core.csproj   -c Release
dotnet build Uvf.Net/UvfLib.Vault/UvfLib.Vault.csproj  -c Release
```

`UvfLib.Master` (and therefore the demos, the full solution, and the test project) additionally requires **StorageLib** — a separate, MIT-licensed storage abstraction library, restored from NuGet as `SmartInVenture.StorageLib`. Cloud connectors and other heavy dependencies live in StorageLib, not in the crypto library, by design. `dotnet test Uvf.Net/UvfLib.Tests` runs the test suite; CI runs it on Linux and Windows for every push and pull request (`.github/workflows/tests.yml`).

## Native library & C ABI

`UvfLib.Master` compiles **Ahead-of-Time (AOT)** to a self-contained native shared library with no .NET runtime dependency, exposing a flat **C-style ABI** via `[UnmanagedCallersOnly]` exports (`TitanVault.dll` / `.so` / `.dylib`). Get it from [Releases or by building it](#getting-the-native-library-for-the-non-net-demos).

Because the ABI is a stable flat C interface, the library is consumable from **any language with C FFI**. **The fastest way to see how is the runnable [`Demo/`](Demo/) — nine languages, all calling the same exports** (P/Invoke, `ctypes`, koffi, JNA, `dlopen`, `libloading`, `purego`, PHP `FFI`). The canonical, compiler-checked contract is the C header [`Bindings/include/titan_vault.h`](Bindings/include/titan_vault.h) (all 54 functions, grouped, with ownership/in-out docs); [`Demo/README.md`](Demo/README.md) lists the full function table and the conventions below.

### ABI conventions (the essentials)

- **Strings in** are passed as a UTF-8 byte pointer **plus an explicit length** (`const unsigned char* ptr, int len`) — they are *not* required to be NUL-terminated.
- **Integer results**: `0` (`TITAN_VAULT_SUCCESS`) means success; negative values are error codes (`-1` invalid parameter, `-2` not found, `-3` invalid password, `-4` access denied, `-5` corrupted, `-6` buffer too small, `-7` unsupported format, `-8` vault rolled back, `-9` vault file changed meanwhile, `-10` vault file missing, `-11` recovery key outdated, `-12` directory not empty, `-13` invalid recovery key, `-14` file busy, `-15` a vault exists already, `-100` internal). Functions that return a handle or string return `NULL` on failure. `titan_vault_get_last_error()` gives the message and `titan_vault_get_last_error_code()` the code of the last failure **on the calling thread**.
- **Seed pins**: `titan_vault_load_uvf_vault*` take the stored pins (32 bytes each); `titan_vault_get_seed_digests` and the `new_seed_digests` output of every edit give the ones to store. See [Seed pins](#seed-pins-store-them-or-an-old-vaultuvf-can-be-brought-back).
- **Waiting**: a call can wait for another handle's call on the same file. A storage callback must not wait for the same file, and a synchronous call inside a task on a one-thread `TaskScheduler` can hang; details in the header.
- **In/out sizes** (`int*`): for `read_file` / `generate_user_keypair` / `get_seed_digests` / `get_vault_users` / `list_directory`, pass the buffer capacity; on `-6` the required size is written back — grow and retry (a directory can grow between the calls, so retry until it fits). For `get_seed_digests`, `get_vault_users` and `list_directory` a NULL buffer asks for the size. No call cuts a list short.
- **Handles** (vaults, streams) are opaque pointers; `NULL` signals failure. Close them with `titan_vault_close_vault` / `titan_vault_close_stream`.
- **Memory ownership**: every string the library returns — `get_version`, `get_last_error`, `read_all_text`, and each entry filled into `list_directory` / `get_vault_users` — is heap-allocated and must be released with `titan_vault_free_string` (which overwrites it first); byte buffers such as seed digests with `titan_vault_free_buffer`. Wipe sensitive buffers with `titan_vault_secure_zero_memory`.
- **Architecture must match the calling process** (an x64 runtime needs the `win-x64` build, not `win-arm64` — relevant under Windows-on-ARM emulation).

> **Native AOT note:** AOT disallows runtime reflection and enables trimming; the cryptographic core and vault layers are AOT-compatible, and JSON serialization uses source generators (`UvfJsonContext`) for that reason.

## Conclusion

The UVF library provides powerful, standards-based, client-side encryption for files — fully interoperable with the UVF and Cryptomator ecosystems. Use it as a managed .NET library, or as a single native component callable from many languages; the runnable [`Demo/`](Demo/) shows every one end to end.

## Credits & acknowledgements

The **Unified Vault Format** and the classic **Cryptomator** vault format are designed by the [Cryptomator](https://cryptomator.org/) team and the [Encryption Alliance](https://github.com/encryption-alliance) (the teams behind Cryptomator and Cyberduck). All credit for the underlying cryptographic design belongs to them.

This project is an **independent C# reimplementation** of those schemes. It is **not affiliated with, endorsed by, or a product of Cryptomator** — "Cryptomator" is referenced only to describe format compatibility. The scheme was reimplemented from scratch, using the official Java [`cryptolib`](https://github.com/cryptomator/cryptolib) purely as a reference (no upstream source is bundled or redistributed in this repository), and with the kind permission of its author, **Sebastian Stenzel**, who confirmed that reimplementing the scheme — and using the Java code as a reference — is welcome. Our sincere thanks to him and the Cryptomator team for the open format and for that confirmation.

