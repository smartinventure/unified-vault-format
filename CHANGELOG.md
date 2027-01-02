# Changelog

## 2.0.0-beta.8 (2027-01-02)

The file formats have not changed since 2.0.0-beta.1.

### Added

- C ABI: the functions for programs that work on the encrypted files below a vault, which .NET has had since
  2.0.0-beta.6. `titan_vault_prepare_sibling` finds the place for another version of a file,
  `titan_vault_is_stored_file_content` tells files with content from those that hold the structure of the vault, and
  `titan_vault_find_stored_file` tells, as JSON, where a file is stored and which files lead to it.

## 2.0.0-beta.7 (2027-01-01)

The file formats have not changed since 2.0.0-beta.1.

### Added

- C ABI: `titan_vault_set_times` sets when a file or directory was last accessed and modified, and
  `titan_vault_get_entry_info` gives size, modification time and kind of an entry in one call. Both use units of 100
  nanoseconds, as Windows does, so a program that compares times finds exactly the one it set.
  `titan_vault_get_file_info` still gives whole seconds.

### Fixed

- Cryptomator vaults: the information about a single directory has its times, as a listing already had.

## 2.0.0-beta.6 (2027-01-01)

The file formats have not changed since 2.0.0-beta.1.

### Added

- For programs that work on the encrypted files below a vault, such as a cache or a sync tool:
  `VaultManager.PrepareSiblingAsync` finds the place in the storage for another version of a file, under another name in
  the same directory of the vault; `PrepareSiblingDirectoryAsync` does so for a directory. A name cannot be changed in the
  storage itself, because the vault would not list the file any more. `VaultManager.IsStoredFileContent` tells files with content from those that hold the structure of the
  vault, of which there must never be two versions. `VaultManager.FindStoredFileAsync` tells where a file is stored and
  which files lead to it, so they can be put back if somebody else deletes the directory before a changed file is uploaded.
  `VaultManager.SurroundingsOf` tells from the stored path alone what has to be beside a file for the vault to list it.

## 2.0.0-beta.5 (2026-12-31)

The UVF format has not changed since 2.0.0-beta.1. In Cryptomator vaults, long names are now stored as Cryptomator
stores them.

### Fixed

- Cryptomator vaults: files and folders with long names (from 147 bytes in UTF-8, where the encrypted name
  exceeds 220 characters) can be opened by Cryptomator, and those written by Cryptomator can be opened here. The folder that stands
  for a long name was called after its hash without the "=" at the end, so each program listed the other's long names but
  could not open them. Folders written by earlier versions are still found and used. For Cryptomator to open such a file
  or folder too, rename it once with this version. Checked in both directions with Cryptomator CLI 0.7.1.

## 2.0.0-beta.4 (2026-12-27)

The file formats have not changed since 2.0.0-beta.1.

### Added

- A read of an encrypted file in the storage can be limited in time: `VaultManager.SetBackingReadTimeout`, in the C ABI
  `titan_vault_set_backing_read_timeout` (milliseconds, 0 = off, the default). A read that the storage does not answer
  in time fails with an `IOException` for that file only, and its later reads and opens fail at once, without asking the
  storage, until the vault is opened again; other files go on. For storages that can block a read for good, such as an rclone mount whose server lost the
  file. The late read goes on in the background into a buffer of its own, never into the caller's memory.

### Fixed

- A read that the storage ends before the length it gave for the file is an `IOException`, not a short read. A storage
  that loses part of a file (an rclone mount answers 0 bytes without an error) no longer passes on a short or empty file.
  UVF files were already refused at their last block; Cryptomator files and reads within a file were not.

## 2.0.0-beta.3 (2026-12-21)

The file formats have not changed since 2.0.0-beta.1.

### Changed

- Uses StorageLib 2.4.0. Vaults on an rclone remote start working sooner: creating a file asks once whether its folder
  is there instead of once per folder level, and rclone reads the top folder ahead when the connection starts. rclone
  can keep folder listings longer (`RcloneConnectionOptions.DirectoryCacheSeconds`) for a remote that reports its
  changes.

## 2.0.0-beta.2 (2026-12-19)

The file formats have not changed since 2.0.0-beta.1.

### Fixed

- `IStorage.TruncateAsync` works for files in a vault, both UVF and Cryptomator. It threw `NotImplementedException`, so
  an application that uses a vault through `IStorage` handles could not overwrite, shorten or extend a file. On Windows
  this made every overwrite of an existing file on a mounted drive fail. `SetLength` on the streams, also through the
  C ABI, worked before. Without a handle (`IntPtr.Zero`), the file at the path is changed.
- `IStorage.FAllocateAsync` no longer throws: it extends the file with zeros, or does nothing when the size is to be kept
  (`FALLOC_FL_KEEP_SIZE`). It reserves no space on the storage. Other modes throw `NotSupportedException`.

## 2.0.0-beta.1 (2026-12-18)

A beta because spec v2 is still a draft: if the final text differs, a later version may be unable to open vaults made
with this one.

TitanVault now writes vaults as the Unified Vault Format specifies them: spec v2 (draft, name shortening) for new
vaults, and it reads spec v1 and v2. **UVF vaults created by TitanVault before 2.0 can no longer be opened, and their
recovery keys can no longer be read.** Copy the files out with 1.x before you update. Cryptomator vaults (format 8)
are not affected.

### UVF format: old -> new

| Area | 1.x | 2.0.0 |
|---|---|---|
| `vault.uvf` integrity | protected header not authenticated; a vault with a replaced header still unlocked | protected header authenticated as JWE AAD |
| Truncated file | a file cut at a block boundary read short, without error | rejected; files whose length is a multiple of 32,740 bytes end in an empty EOF block |
| Long names | names over 131 bytes cut irreversibly; the file was missing from listings | shortened reversibly above a threshold (spec v2, default 220 bytes), name kept in a sidecar |
| Admin password change | silently removed every other user | keeps all users; a new seed is added |
| Payload | own layout: `keys[]`, `seeds[]` with dates, `kdf` object, `rootDirId` | `fileFormat`, `nameFormat`, `seeds` map, `initialSeed`, `latestSeed`, `kdf`, `kdfSalt`, `recipientDetails` |
| Seed ID | counter 1, 2, 3 ... | first 4 bytes of `kdf(seed, 32, "seedDigest")` |
| Block size | cleartext 32,768 bytes, on disk 32,796 bytes | cleartext 32,740 bytes, on disk 32,768 bytes |
| Block number in AD | int64 big-endian | uint32 big-endian |
| Header version byte | 0 | the spec version (1 or 2) |
| Header key | context `fileHeader` for files, directories and symlinks | separate contexts `fileHeader`, `dirHeader`, `symlinkHeader` |
| Names | no normalization, no checks after decryption | NFC before encryption, strict checks after decryption |
| `kid` | `uvflib.net.*` | reverse domain name `io.speedbits.uvf.*` |
| PBES2 salt | `p2s` only | `alg` ‖ 0x00 ‖ `p2s` (RFC 7518, section 4.8.1.1) |
| ECDH-ES+A256KW | Concat KDF AlgorithmID `A256KW`, `epk` as SPKI string | AlgorithmID `ECDH-ES+A256KW`, `epk` as JWK |
| scrypt admin | invented `uvf.scrypt+A256KW` with an extra `crit` entry | `alg: A256KW` with vendor parameters |
| Recipient public keys | in the clear (`uvf_user_pubkey`) | only inside the encrypted payload |
| Add or remove a user | same CEK, no new seed | fresh CEK on every save; removing a user adds a seed |
| Rollback protection | none | seed pins, stored by the application outside the vault |
| Plain-names mode | `encryptFilenames: false` | removed; names are always encrypted |

Every password change (admin or user), user removal, key rotation and recovery adds a new seed. The spec requires it
only for a compromised password; the library cannot tell the difference.

### Password costs

- PBES2-HS512+A256KW (admin and password users): 210,000 iterations by default, 210,000 to 1,000,000 accepted when a
  vault is created. **Other UVF applications must allow 210,000 iterations.** jose-jwt, for example, refuses more than
  120,000 by default; its limit is configurable.
- scrypt (admin only): N from 2^15 to 2^17, r = 8, p = 1.
- A password user's `p2s` and `p2c` stay the same until that user's password changes. RFC 7518, section 4.8.1.1, asks
  for a new `p2s` for every encryption; this is a deliberate deviation, see the README ("Password users").

### C ABI (breaking; no compatibility shims)

Changed signatures:

- `titan_vault_create_uvf_vault`: the old `encrypt_filenames` argument is now `name_shortening_threshold`
  (0 = recommended, 220; -1 = off; otherwise at least 46). The old value 1 is invalid and gives
  `TITAN_VAULT_ERROR_INVALID_PARAMETER`.
- `titan_vault_load_uvf_vault`, `titan_vault_load_uvf_vault_with_key`: two trailing parameters, the seed pins
  (`const unsigned char* seed_pins, int seed_pin_count`, 32 bytes each; NULL/0 = none).
- `titan_vault_add_user`, `titan_vault_add_user_by_public_key`, `titan_vault_remove_user`,
  `titan_vault_change_uvf_user_password`, `titan_vault_change_uvf_admin_password`, `titan_vault_rotate_keys`: seed pins
  in, the new seed digests out (`unsigned char** new_seed_digests, int* new_seed_digest_count`, freed with
  `titan_vault_free_buffer`).
- `titan_vault_rotate_keys`: the `vault_format` parameter is gone; it rotates the seed of a UVF vault.
- `titan_vault_get_vault_users`: seed pins in, and an optional second array with the public key fingerprint of each
  user (NULL for the admin and password users). `*max_users` is in/out: it gets the number of users, and a NULL or too
  small array gives `INSUFFICIENT_BUFFER` (`-6`) with nothing allocated. Before, the list was cut to the capacity
  without telling the caller.

New functions:

- `titan_vault_get_last_error_code`: the code of the last failure on the calling thread.
- `titan_vault_get_seed_digests`: the digests to pin after loading a vault.
- `titan_vault_replace_compromised_uvf_admin_password`: changes an admin password that somebody else may know and
  removes all password users.
- `titan_vault_public_key_fingerprint`: the fingerprint of a user's own public key, to compare with the list of users.
- `titan_vault_create_recovery_key`, `titan_vault_recover_uvf_vault` (returns the new recovery key).
- `titan_vault_delete_empty_directory`: deletes a directory only if it is empty.
- `titan_vault_free_buffer`.

Removed: `titan_vault_rotate_keys_pubkey` (it did the same as `titan_vault_rotate_keys`).

New error codes: `-8` VAULT_ROLLED_BACK, `-9` VAULT_FILE_CHANGED, `-10` VAULT_FILE_MISSING, `-11`
RECOVERY_KEY_OUTDATED, `-12` DIRECTORY_NOT_EMPTY, `-13` INVALID_RECOVERY_KEY, `-14` FILE_BUSY
(`titan_vault_delete_directory` of a Cryptomator vault refused because a file inside is being read or written at
that moment). A wrong password stays `-3`.

Other ABI behavior:

- The last error message and code are per thread. Read them on the thread that made the failing call.
- Every export that works on an entry of an open vault (open read/write/random-write/with flags, the stream calls,
  `titan_vault_get_file_info`, the exists checks, `titan_vault_list_directory`, the deletes, `titan_vault_move`,
  `titan_vault_create_directory`, read/write file and the text calls) maps a failure to its code by the same rules as
  the vault-level exports. Before, most reported every failure as `INTERNAL` (`-100`). A missing entry is now
  `VAULT_NOT_FOUND` (`-2`) for `titan_vault_get_file_info`, the open calls without `O_CREAT`, read file, the text read,
  the deletes, `titan_vault_move` (missing source or destination directory) and `titan_vault_list_directory`.
- Opening or reading a damaged file is `VAULT_CORRUPTED` (`-5`) in both formats: a header or block that fails
  authentication, a file shorter than its header, a UVF header without the signature or with an unknown seed, and a UVF
  file that ends inside a block. Before, it was `INTERNAL`, or `INVALID_PARAMETER` for a UVF header without the
  signature. An error of the storage, and a fault of the platform's cryptography, is never `-5`. Not covered: a
  Cryptomator file whose last block is shorter than its nonce and tag reads as if that block were not there, as in
  cryptofs.
- A Cryptomator file whose ciphertext has a size no file can have (shorter than its header, or a last block shorter
  than its nonce and tag) is listed, and reported by `titan_vault_get_file_info` / `GetFileInfoAsync`, with size 0, as
  cryptofs does; a warning names its ciphertext name only. Before, it failed the listing of its whole folder and the
  file info with `INVALID_PARAMETER` (`-1`; .NET: `ArgumentException`).
- `titan_vault_read_file` returns the code of a failed read and sets `*buffer_size` to 0 on every error but
  `INSUFFICIENT_BUFFER`, also for a missing file and an invalid argument.
- `titan_vault_open_stream_with_flags` follows POSIX `open`. Only `O_WRONLY|O_TRUNC` replaces the file. `O_RDWR`, and
  `O_WRONLY` without `O_TRUNC`, keep the content and write over it in place; `O_TRUNC` empties it first and `O_APPEND`
  starts at the end (only when opened: a seek moves later writes elsewhere). `O_RDONLY|O_TRUNC` is `INVALID_PARAMETER`
  (`-1`). Before, `O_WRONLY` without `O_TRUNC` (also with `O_APPEND`) silently replaced the whole file, `O_RDWR` gave a
  stream that could not write, `O_RDONLY|O_TRUNC` was opened without truncating, and `O_TRUNC` with a write mode failed
  with `INTERNAL` and left the file open (so it could not be deleted). The same holds for `IStreamStorage.OpenAsync` in
  .NET. An open that fails after the file was opened closes it again.
- The header comments of the entry calls say which codes each returns.
- `titan_vault_list_directory` follows the same size rule as `titan_vault_get_vault_users`: `*max_entries` gets the
  number of entries, and a too small array (or NULL while there are entries) gives `INSUFFICIENT_BUFFER` (`-6`) with
  nothing allocated. Before, the list was cut to the capacity without telling the caller.
- `titan_vault_free_string` overwrites the string before freeing it. Returned strings are encoded straight into
  native memory, so no managed copy of a returned recovery key stays behind.
- `titan_vault_get_vault_users` lists a recipient without user ID as `kid:` and its key ID (before: the bare key ID),
  so nobody can be listed as `admin` but the administrator. Two recipients with the same user ID, one with a password
  and one with a key pair, which only another program can create, are listed that way too, so no two entries are the
  same; before, an added key pair could hide behind a user's name. `titan_vault_remove_user`
  takes such a name and removes that recipient, also if the list is older and the recipient is listed by its user ID
  by now. `titan_vault_add_user` and `titan_vault_add_user_by_public_key` refuse
  the user ID `admin` and IDs that start with `kid:`, in any case, with `INVALID_PARAMETER` (`-1`). Before, a user
  named `admin`, or a foreign recipient whose key ID was `admin`, looked exactly like the administrator.
- `titan_vault_read_all_text` of an empty file returns an allocated empty string (free it with
  `titan_vault_free_string`). Before, it returned NULL, which looked like an error, and the last error code was stale.
  No other function that returns a string returns NULL on success either.
- A wrong password of a Cryptomator vault is `INVALID_PASSWORD` (`-3`) on every call. Before,
  `titan_vault_change_cryptomator_password` gave `INTERNAL` (`-100`). `titan_vault_load_cryptomator_vault` gave `-3` for
  errors that have nothing to do with the password too. Now a `masterkey.cryptomator` without read permission is
  `ACCESS_DENIED` (`-4`), a damaged one `VAULT_CORRUPTED` (`-5`) and a missing one `VAULT_NOT_FOUND` (`-2`), for load,
  password change and recovery key alike.
- `titan_vault_load_uvf_vault` and `titan_vault_load_uvf_vault_with_key` take any `user_id` pointer with length 0 as "no
  user ID", as 1.x did.
- Creating a vault in a folder that already has one, UVF or Cryptomator, fails with the new code `VAULT_EXISTS` (`-15`)
  and leaves it untouched. Before, `titan_vault_create_uvf_vault` and `titan_vault_create_cryptomator_vault` silently
  replaced its key file, after which nothing in it could be read. If only files of interrupted saves of `vault.uvf` are
  left, the code is `VAULT_FILE_MISSING` (`-10`). `titan_vault_create_cryptomator_vault` gives the same codes for other
  errors as the other calls (before, always `INTERNAL`, `-100`).
- `titan_vault_backup_files` gives the same codes as the other calls: `VAULT_CORRUPTED` (`-5`) for a vault file that is too
  large to be one, `VAULT_NOT_FOUND` (`-2`) for a folder without a vault (before: `INTERNAL`, `-100`, and an empty
  backup folder), `INTERNAL` (`-100`) for an existing backup without `overwrite_existing` and for a full disk. Before,
  the others were `ACCESS_DENIED` (`-4`), which now only means missing permissions.
- `titan_vault_detect_vault_format` and `titan_vault_backup_files` recognize a UVF vault whose save was interrupted
  (only `vault.uvf.<32 hex digits>.tmp` left) and back that file up too.

### .NET API (breaking)

- `VaultManager.CreateUvfVaultAsync` takes `UvfVaultOptions` (spec version, name shortening threshold, KDF) instead of
  `encryptFilenames`.
- Loading and every edit of `vault.uvf` take `SeedPins`. The static edits (`AddUserToVaultAsync`, `RotateVaultKeysAsync`,
  ...) return the digests to pin; on an open vault, `VaultManager.SeedDigests` gives them.
- `ReplaceCompromisedAdminPasswordAsync` / `ReplaceCompromisedUvfAdminPasswordAsync` next to the routine
  `ChangeAdminPasswordAsync`.
- `RecoverUvfVaultAsync` takes the pins as last parameter and returns the new recovery key.
- `GetVaultUsersAsync` returns `VaultRecipient` with a public key fingerprint; `VaultRecipient.FingerprintOf` computes a
  user's own.
- `DeleteEmptyDirectoryAsync` throws `DirectoryNotEmptyException` if the directory has any content, including entries
  that listings hide (sync conflict copies of name-shortening sidecars, sidecars with anything but a complete name,
  rejected names, other stray files and folders). In a UVF vault only `dir.uvf`, temporary files and what an
  interrupted creation leaves (a folder with only a temporary `dir.uvf`, an empty or complete sidecar) may be left, in
  Cryptomator only `dirid.c9r`.
- A move of a directory onto an existing directory replaces it only under the same rule. Before, the destination's
  hidden entries were deleted with it: in UVF sidecar conflict copies and sidecars with other content, in Cryptomator
  every file that the listing does not show. The check and the deletion cannot race with a
  file being created in the directory through the same vault. UVF and Cryptomator. A destination that is not empty
  throws `DirectoryNotEmptyException` (C ABI: `DIRECTORY_NOT_EMPTY`, `-12`), as `DeleteEmptyDirectoryAsync` does;
  before, a plain `IOException`.
- Opening, reading or changing a damaged file through the vault (streams, handles, `ReadAllBytesAsync` and the like)
  throws `DamagedFileException`, an `IOException` whose inner exception is the error of the decryption. Before, that
  error came out as it was: `AuthenticationFailedException`, `InvalidCiphertextException`,
  `AuthenticationTagMismatchException`, or `ArgumentException` for a UVF header without the signature. Only these count
  as damage; an `ArgumentException` or `IOException` of the storage and any other `CryptographicException` pass
  through as they are.
- The file header cryptors throw `InvalidCiphertextException` for a header that is too short (both formats) or does not
  start with the UVF signature. Before, `ArgumentException`. Decryption turns only a failed authentication tag
  (`AuthenticationTagMismatchException`) into `AuthenticationFailedException`; any other `CryptographicException`
  passes through. Before, every `CryptographicException` became `AuthenticationFailedException`, and a chunk read by
  a random-write stream turned any error, also one of the storage, into a `CryptoException`.
- Deleting a Cryptomator directory while a file inside is being read or written throws `FileBusyException`, an
  `IOException`, unwrapped. Before, a plain `IOException` wrapped in another one.
- New exceptions: `DamagedFileException`, `FileBusyException`, `VaultFileRolledBackException`,
  `VaultFileChangedException`, `VaultFileMissingException`, `RecoveryKeyOutdatedException`, `DirectoryNotEmptyException`,
  `VaultExistsException` (an `IOException`: `CreateUvfVaultAsync` and `CreateCryptomatorVaultAsync` never replace a vault).
  `VaultHandler.CreateNewCryptomatorV8Vault` and `CreateNewCryptomatorV8VaultComplete` throw it too; before, they replaced
  the key files.
- A wrong password of a Cryptomator vault throws `InvalidCredentialException` (before: `UnauthorizedAccessException`, which
  now only the storage throws), a damaged `masterkey.cryptomator` `InvalidVaultFileException`.
- `CryptomatorPathTranslator.DeleteDirectoryAsync` is gone. It deleted the content directory of the directory itself
  and its folder, but left those of the directories below. Delete directories through the vault
  (`VaultManager.DeleteDirectoryAsync` or the decorator).
- `CryptomatorPathTranslator.LoadDirectoryMetadataFromDirC9rAsync` reads a `dir.c9r` of at most 1000 bytes and
  throws `DirectoryNotFoundException` for one that is missing, empty, larger or only white space. Before, it read any
  size and threw `InvalidDataException` for an empty one.
- `UvfPayload.Seeds` maps seed IDs to the seed bytes (`byte[]`), decoded straight from the JSON; no seed is held as a
  string any more. `UvfPayload` is `IDisposable`: `Dispose` wipes the seeds. `UvfPayload.Clone` is public. The
  payload in `UvfVaultFile.Payload` belongs to the file, which wipes it when it is disposed or saved; clone it to keep
  it longer. Before, the seeds were base64url strings that stayed in memory until the garbage collector reused it,
  also after the vault was locked.
- `UVFMasterkeyImpl.SubKey` derives only with the one output length the spec gives each KDF context and throws an
  `ArgumentException` for any other (or an unknown context), as `UvfKdf.Derive` does.
- User IDs `admin` and those that start with `kid:` (in any case) are reserved: adding such a user throws
  `ArgumentException`, and a recipient whose kid holds one has no `VaultRecipient.UserId`. `VaultRecipient.Name` gives
  the name to list (`UserId`, or `kid:` and the kid); `VaultRecipient.AdminName` is the administrator's.
  `VaultRecipient.IsUserIdShared` says that another recipient has the same user ID; `Name` is `kid:` and the kid then.
  `VaultRecipient.KeyIdName` is always that form.
  `VaultManager.RemoveRecipientFromVaultAsync` removes a recipient of a vault folder by kid.
- `VaultManager.DetectVaultFormat` and `BackupVaultFilesAsync` throw a `FileNotFoundException` for a folder without a
  vault (before: `InvalidOperationException`).
- `UvfLib.Vault.VaultHelpers.CryptomatorVault` is gone. Nothing used it, and it turned `\` into `/` in names, which
  Cryptomator keeps as they are. Open Cryptomator vaults through `VaultManager`.

### Behavior

- Several handles on one file in one vault take turns: every write call is atomic for the other handles, unflushed
  data is visible to them at once, and for overlapping bytes the last write wins, byte by byte. See the README.
- Cryptomator: overwriting an existing file with a long name (stored in a `.c9s` folder) now truncates it first. Before,
  blocks of the old, longer content stayed behind the new content. New files are written byte for byte as before.
- Cryptomator: a backslash is no longer a path separator. As in Cryptomator, only `/` separates names, so on Linux and
  macOS `\` is an ordinary character of a name: `/a\b` is one entry, and deleting it no longer deletes `/a/b` with
  its content. On Windows, where no name can contain one, a path with a backslash is refused (`InvalidNameException`,
  wrapped in `IOException` by changing calls; the exists checks answer false). This holds for every call, including
  `VaultManager`, which no longer turns backslashes into slashes for Cryptomator vaults.
- Cryptomator: `SetTimesAsync` and `ChownAsync` change the stored entry (the file with the ciphertext, the folder of a
  directory, the content directory of the root) instead of passing the cleartext path to the storage. A missing entry
  throws `FileNotFoundException`.
- Cryptomator: listing and moving directories work on storages that list a file by its whole path (`MemoryStorage`).
- Cryptomator: `FileExistsAsync` and `DirectoryExistsAsync` throw an `IOException` when the storage fails, as they do
  for UVF vaults, instead of answering false. "No" means that there is no such entry, or that a directory on the way is
  missing or damaged. An `ArgumentException` of the storage is an error too, no longer an answer "no".
- Cryptomator: a directory with a long name (a `.c9s` folder) inside another directory gets its `name.c9s` in its own
  folder, as Cryptomator writes it. Before, the file went to a stray folder inside the parent's folder, so Cryptomator
  did not show the directory, and on storages that do not create missing folders (`MemoryStorage`) creating it failed.
  Directories created so by earlier versions stay hidden from Cryptomator.
- Cryptomator: deleting a directory deletes everything below it, also the content directories of nested directories,
  which stayed behind before. It works on storages that delete only empty folders (`MemoryStorage`, SFTP). It goes
  depth first, and each directory leaves the vault in one step: its `dir.c9r` gets a temporary name
  (`dir.c9r.<32 hex digits>.tmp`), and only then are its content directory and folder deleted. After an interruption
  the directory either still exists with fewer entries, or it is gone and only unused files are left; deleting it
  again, deleting its parent, or creating or moving a directory or file to its name finishes the work. Listings no
  longer show a `.c9r` folder with neither a `dir.c9r` nor a `symlink.c9r`. `DeleteEmptyDirectoryAsync` and a move
  onto an empty directory delete the same way. A file that is being read or written at that moment stops the deletion
  with a `FileBusyException` (an `IOException`); a handle that stays open on a deleted file never reaches a new file of the same name.
- Cryptomator: deleting a directory never follows a link of the file system: a link inside is deleted as a link (on a
  `LocalStorage`; storages that cannot delete a link without following it refuse with an `IOException`), and a content
  directory that is a link, or holds the ID of another directory, stops the deletion before the first change. A
  `dir.c9r` is followed only from a folder whose name the listing accepts: of a sync conflict copy such as
  `name (1).c9r` only the folder is deleted, the directory its `dir.c9r` points to stays. Where links cannot be
  recognized (rclone), such a folder that may lead to a directory in use stops the deletion.
- Cryptomator: creating a directory that exists but has lost its content directory (Cryptomator deletes that first, so
  an interrupted deletion leaves this) gives it an empty one. Before, the directory stayed listed but could not be
  entered.
- Cryptomator: a listing leaves out a `.c9r` name that does not decrypt, such as the copies a sync service makes when
  two versions meet (`dirid (1).c9r`, `name (1).c9r`), and logs its ciphertext name, as Cryptomator does. Before, one
  such name made the whole listing fail.
- Cryptomator: a file with a long name (stored as a `<hash>.c9s` folder with `contents.c9r` and `name.c9s`) works
  through handles as through streams: opening it to create, truncate, read or write, `SetLength`, `SetTimesAsync` and
  `GetFileInfoAsync` all use its `contents.c9r`, as Cryptomator does. Before, creating it through a handle stored a
  plain file `<hash>.c9s` that neither a listing nor Cryptomator showed, and opening an existing one through a handle
  failed ("Not a file"). Creating it through a handle now writes what a stream writes: the folder, `name.c9s`, then
  `contents.c9r`. cryptofs writes `name.c9s` after it opened `contents.c9r`; writing it first leaves no `contents.c9r`
  that no listing shows if the creation is interrupted. The bytes in the end are the same. `IStreamStorage.OpenAsync` with `Create` keeps the content of such a file that somebody else created
  meanwhile, as it does for short names; before, it truncated it.
- Cryptomator: a listing reports the times of a file with a long name from its `contents.c9r`, as `GetFileInfoAsync`
  does and `SetTimesAsync` sets them, and as Cryptomator does for both. Before, it reported those of the `.c9s` folder,
  so a time that was set did not show in a listing.
- Cryptomator: moving a file to or from a long name moves only its ciphertext, as Cryptomator does: into a new
  `<hash>.c9s` folder with its `name.c9s` when the new name is long, and the old `.c9s` folder is deleted when the old
  name was long. Before, a move to a long name stored a plain file `<hash>.c9s`, a move from a long to a short name a
  `.c9r` folder, and a move between long names kept the old `name.c9s`; each made the file invisible. A `name.c9s`
  whose size is not that of the name it must hold (an interrupted write) is written again when the file is created or
  moved there. Moving a file onto a directory throws an `IOException`. Moving a file to its own name does nothing with
  `overwrite: true`; with `overwrite: false` it throws an `IOException`, as the destination exists.
  Directories already moved correctly between short and long names.
- Cryptomator: deleting a file with a long name works on storages that delete only empty folders (`MemoryStorage`,
  SFTP). Its `contents.c9r` goes first, which takes the file out of the vault, then its `.c9s` folder with everything
  in it, also files of others, as Cryptomator deletes it; where links cannot be recognized (rclone), a file there that
  neither this library nor Cryptomator writes stops the deletion before the first change. After an interruption,
  deleting the file again finishes the work and succeeds. A `.c9r` or `.c9s` folder that holds nothing but files of
  the vault format and no entry (a `name.c9s` alone, as an interrupted deletion, move or creation of a long-named file
  leaves, or nothing, as an interrupted creation of a directory leaves) is removed like the leftover of a directory
  deletion: when a file or directory is created, moved or deleted at its name, unless a file is being created or moved
  there at that moment.
- A handle whose file is deleted, or replaced by a move, while it is open never reaches the new file at its path
  (both formats). On a `LocalStorage` it keeps reading and writing the deleted file, as POSIX does. On storages reached
  through their own handle operations (SFTP, rclone and other storages whose handles are numbers) its writes, cuts and
  flushes fail with an `IOException` once the file is known to be gone (the deletion or the replacing move succeeded, or
  after a failed deletion the storage said the file is no longer there), and reading goes on. Closing it gives up what it still held, as the
  file is gone, and throws an `IOException` if that was anything it had accepted, so the loss is never silent. Where a
  failed move or deletion leaves it unclear whether the file is still there (the storage did not answer, or a failed
  move may have taken it along), the handle keeps writing until the vault does something at that path again (a
  deletion, a move from or to it, a new file there, or any other open), or deletes or moves a folder above it; from then
  on it is taken for gone. A move that may not replace its destination and fails leaves a handle open on the
  destination as it is: the destination was never replaced, even if it came into being just before the move.
  On a `MemoryStorage` (since StorageLib 2.3.1) a handle refers to the file it opened: its writes stay with that file, and
  the vault closes it as any other. Before, such a handle overwrote the new file on `MemoryStorage` and numbered-handle
  storages. A handle open on a file that is moved keeps working, and what it writes after the move reaches the moved
  file, also on `MemoryStorage`, where it was lost before.
- Cryptomator: one rule reads a `dir.c9r` everywhere (listing, exists checks, path resolution, deletion), with the size
  limits of cryptofs: a `dir.c9r` that is empty or larger than 1000 bytes is damaged. Unlike cryptofs, which takes the
  bytes as they are, white space around the ID is trimmed (as before), so a `dir.c9r` of only white space is damaged
  too, and the ID is read as ASCII. Cryptomator writes a bare UUID, which both read alike. Before, path resolution read
  one of any size and the deletion one of up to 4096 bytes. As in Cryptomator, the listing leaves out a directory that
  cannot be entered (damaged `dir.c9r`, or missing content directory), which the exists check already denied. A
  storage error of any type (also SSH.NET's, which are no `IOException`) while an entry with a long name is looked at,
  also while its `name.c9s` is read, fails the listing, as for a short name, instead of hiding the entry. Only a
  `name.c9s` that is missing, empty or does not decrypt makes the listing skip the entry. cryptofs skips such an entry
  on any I/O error as well. A `name.c9s` larger than 10 KiB is not read and its entry is skipped, as cryptofs does
  (`LongFileNameProvider.MAX_FILENAME_BUFFER_SIZE`); before, any size was read into memory, so one huge or hostile
  file could exhaust the memory and make the whole folder unlistable. A `name.c9s` is read to its end even from a
  storage that reads fewer bytes than asked for; before, only the first read counted and the rest of the buffer was
  used uninitialized. An `ArgumentException` or `FormatException` skips the entry only when it comes from decrypting
  the name, no longer when the storage throws it while the file is read. Deleting a directory uses the same 10 KiB
  limit; before, it read a `name.c9s` only up to 4 KiB, so a listed long-named directory with a larger one was deleted
  without its content directory.
- Cryptomator: the content directory that an interrupted directory deletion left is deleted later only if its
  `dirid.c9r` names the deleted directory; one that names another directory (as a link that cannot be recognized
  shows it) stays.
- Cryptomator: deleting an empty directory, or replacing one by a move, on a storage where links cannot be recognized
  (rclone) throws before the first change if its folder holds a file that is not the vault's. Before, the directory
  was taken out of the vault first and its folder then left behind.
- Cryptomator: creating a directory with its parents clears what an interrupted deletion left at every level on the
  way, not only at the last one.
- AES key wrap (`AesKeyWrap`, used for every A256KW recipient and for Cryptomator's masterkey file) runs on .NET's
  AES instead of BouncyCastle, whose engine kept unwiped copies of every key encryption key and its round keys. The
  bytes are the same (RFC 3394 vectors). Wrapping an empty key throws `ArgumentException`; before,
  `CryptographicException`.
- A UVF recovery key with more words than the longest possible key (65535 seeds, 1,525,211 words), or with a word or
  list number longer than 16 characters, is refused with a `FormatException` before anything is allocated (C ABI:
  `INVALID_RECOVERY_KEY`). Before, any input was split and decoded, so a huge paste could exhaust the memory.
- Opening `vault.uvf`: a recipient entry whose key material the platform's cryptography refuses
  (`CryptographicException`) is skipped like a malformed one. Before, the exception ended the search, so a later entry
  that fitted was never tried, and the caller got an untyped error.
- The files that hold the keys (`vault.uvf` and the files of interrupted saves of it, `masterkey.cryptomator`,
  `vault.cryptomator`) are read whole into memory only up to 4 MiB. A larger one (a damaged file system, a crafted
  stick) is refused before anything is allocated with an `InvalidVaultFileException` that names it (C ABI:
  `VAULT_CORRUPTED`, `-5`); a file of an interrupted save that is too large counts as incomplete. This holds for
  loading, editing, recovery, recovery keys, backups and the Cryptomator password change. Before, any size was
  allocated, so one such file could exhaust the memory at every unlock, and one over 2 GiB failed with an
  `OverflowException`.
- An open that fails closes the file again; if that close fails too, the error of the open is thrown (the close's
  error is kept in its `Exception.Data`). Before, the close's error replaced it, so a damaged file could come out as a
  storage error instead of `DamagedFileException` (C ABI `-5`).
- The text of `RecoveryKeyDocument` says which changes outdate a printed UVF recovery key.
- PKCS#12 export and `P384KeyPair.Load` work on Linux and macOS: the certificate's friendly name is set only on Windows
  (the setter throws elsewhere), and a P-384 key is recognized by its curve OID instead of a Windows-only name.
- Creating a Cryptomator vault that fails half-way deletes the key files it has written, so it can be repeated
  (`VaultManager` and `VaultHandler.CreateNewCryptomatorV8VaultComplete`). Files that somebody else creates there at the
  same time are neither replaced nor deleted (`VaultExistsException`); on storages that can't check and move in one
  step, also a local folder on Linux, a gap of a moment remains between two processes. A leftover
  `masterkey.cryptomator.<32 hex digits>.tmp` or `vault.cryptomator.<32 hex digits>.tmp` doesn't stop it.
- `ChangeCryptomatorVaultPasswordAsync` (`titan_vault_change_cryptomator_password`) writes a new `masterkey.cryptomator` and
  renames it over the old one. Before, it wrote over the only copy of the keys, so a power cut could destroy it. The
  folder must be writable now, not only the file. The new file keeps the permissions of the old one (on Linux and
  macOS), but belongs to the user and group of the process; an owner that has to stay must be set again. If
  `masterkey.cryptomator` is a symbolic link, the file it leads to is replaced and the link stays.
- Windows refuses to move a file over one that is open. If one of the two files of a Cryptomator vault had only been
  created and nothing was written yet, the vault then no longer knew that the other one was open, so a second handle on
  it and the first one overwrote each other's data. Now a later handle shares the file with the first one. That is also so
  for any other failed move on a local folder that left the files as they were. On other storages, it is still not so if
  nothing was written yet to the file at the destination: what is there then can be a part of the moved file.
- A folder of the vault that is given with a double `/` (`/vault//`), or on Windows with a `\` at its end, did not stop a
  file from being created in a directory that was deleted at that moment. The file was reported as stored, but belonged to
  no directory. Now the deletion or the creation fails, as with any other folder.
- On Windows, the storage below a vault gets paths with `/` only, also if the folder of the vault was given with `\`.
  Before, they had `\` in places (`/d/44/XYZ\name.uvf`). StorageLib's local, SFTP, rclone and memory storages read both
  alike, so nothing changes with them. Another `IStorage` that takes `\` as part of a name, as object stores do, got a layout that no other system finds.
- Seeds are also wiped when a decrypted `vault.uvf` is refused (for instance an older one, with pins), and when a
  recovery fails because the new password is not valid.

### Build

- `UvfLib.Master` depends on `SmartInVenture.StorageLib` 2.3.2 (was 2.2.1). Its `MemoryStorage` handles refer to the
  file they opened and follow moves, so the vault no longer keeps a `MemoryStorage` handle open after its file was
  deleted, replaced or moved while something else is at that path. On Windows, the times of a folder can be set.
- A Release build of `UvfLib.Master` without `-r` targets the machine that builds it instead of always `win-x64`, so
  `dotnet test -c Release` works on Linux x64/arm64 and Windows. A publish with `-r` is unchanged.
- CI (`.github/workflows/tests.yml`) runs the tests on Linux and Windows.
