#ifndef TITAN_VAULT_H
#define TITAN_VAULT_H

/*
 * =============================================================================
 * TitanVault - Native C API for UVF and Cryptomator Vault Operations
 * =============================================================================
 *
 * This header is the canonical C ABI contract for the TitanVault native library
 * (UVF.NET). It is consumed directly by C/C++ and as the input for Rust
 * (bindgen), Go (cgo), and Swift (module map) bindings. Every signature here
 * matches the native exports exactly.
 *
 * Conventions:
 *   - Strings cross the boundary as a UTF-8 byte pointer plus an explicit byte
 *     length (never assumed to be NUL-terminated on input). The companion
 *     "*_length" parameter is the number of bytes, not characters.
 *   - Functions returning int: 0 (TITAN_VAULT_SUCCESS) means success; a negative
 *     value is an error code. Some functions (file_exists, directory_exists,
 *     list_directory, get_vault_users, stream_read, stream_write) return a
 *     non-negative count/flag on success instead.
 *   - After ANY failure, titan_vault_get_last_error_code() gives the code and
 *     titan_vault_get_last_error() a human-readable message. Both are kept per
 *     calling thread (like errno): read them on the thread that made the call,
 *     before its next call. Calls that succeed don't reset them. This is the
 *     only way to get the code of a call that returns a handle or a string.
 *     "Thread" is the operating system's. A runtime that moves its own light
 *     threads between OS threads must prevent that from the call until the
 *     error is read: in Go, runtime.LockOSThread() before the call and
 *     runtime.UnlockOSThread() after titan_vault_get_last_error*(). Otherwise
 *     the code and message can be those of another call.
 *   - Functions returning char*: the result is a heap-allocated, NUL-terminated
 *     UTF-8 string owned by the caller. Free it with titan_vault_free_string(),
 *     which overwrites it first (recovery keys are secrets). The same applies to
 *     every per-entry string produced by titan_vault_list_directory() and
 *     titan_vault_get_vault_users() (each element must be freed individually).
 *   - Functions returning TitanVaultHandle: NULL indicates failure. A vault
 *     handle is released with titan_vault_close_vault(); a stream handle with
 *     titan_vault_close_stream().
 *   - Pointer parameters named "*_size" / "*_buffer_size" are in/out: on input
 *     they hold the caller's buffer capacity; on output the required size.
 *
 * Seed pins (UVF): a vault.uvf that somebody replaced with an older copy would
 * bring back removed users and old passwords. To notice that, store the vault's
 * SEED DIGESTS (32 bytes each, not secret) OUTSIDE the vault, where nobody with
 * access to the vault's storage can change them, after every load and every
 * change, and pass them as "seed pins" the next time:
 *   - every function that opens vault.uvf takes
 *       const unsigned char* seed_pins, int seed_pin_count
 *     (seed_pin_count digests of 32 bytes back to back; NULL/0 = none, e.g. the
 *     first time). A file that lacks a pinned seed is refused with
 *     TITAN_VAULT_ERROR_VAULT_ROLLED_BACK.
 *   - after a load, titan_vault_get_seed_digests() gives the digests to store.
 *   - every function that changes vault.uvf hands them back in
 *       unsigned char** new_seed_digests, int* new_seed_digest_count
 *     (allocated by the library, free with titan_vault_free_buffer(); pass NULL
 *     for both if not wanted; set to NULL/0 when the call fails).
 *   Without pins, a rolled-back vault.uvf is not detected.
 *
 * Waiting and threads: calls are synchronous. A call on a file can wait until
 * another handle of the SAME file has finished its current read, write or
 * flush. Therefore code that runs while a library call is in progress (e.g. a
 * storage callback) must not itself wait for a call on the same file. In a .NET
 * host, a synchronous call made from a task that runs on a TaskScheduler with a
 * single thread can hang. The C ABI has no cancellation.
 * =============================================================================
 */

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* =============================================================================
 * Return codes
 * ========================================================================== */
#define TITAN_VAULT_SUCCESS                    0
#define TITAN_VAULT_ERROR_INVALID_PARAMETER   -1
#define TITAN_VAULT_ERROR_VAULT_NOT_FOUND     -2
#define TITAN_VAULT_ERROR_INVALID_PASSWORD    -3
#define TITAN_VAULT_ERROR_ACCESS_DENIED       -4
#define TITAN_VAULT_ERROR_VAULT_CORRUPTED     -5
#define TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER -6
#define TITAN_VAULT_ERROR_UNSUPPORTED_FORMAT  -7
/* vault.uvf lacks a pinned seed: somebody put an older version back, or forged
 * one. Do not use the vault; restore the latest vault.uvf. */
#define TITAN_VAULT_ERROR_VAULT_ROLLED_BACK   -8
/* Another program saved vault.uvf while this call was changing it. Nothing was
 * written. Load the vault again and repeat the change. */
#define TITAN_VAULT_ERROR_VAULT_FILE_CHANGED  -9
/* vault.uvf is missing and files of interrupted saves (vault.uvf.<32 hex>.tmp)
 * are left, of which none can be chosen automatically. Nothing was changed. The
 * administrator renames the current one (normally the newest) to vault.uvf;
 * the message names the files. */
#define TITAN_VAULT_ERROR_VAULT_FILE_MISSING  -10
/* The recovery key is older than the vault: a file or a pinned seed needs a
 * seed it lacks (a key rotation, user removal or password change happened
 * after it was created). Nothing was written. Use the newer recovery key. */
#define TITAN_VAULT_ERROR_RECOVERY_KEY_OUTDATED -11
/* titan_vault_delete_empty_directory: the directory has content, also counting
 * entries that a listing hides (sidecar conflict copies, stray files), or a
 * file is being created in it. Nothing was deleted. */
#define TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY -12
/* The recovery key is incomplete, contains a wrong word, has a pre-2.0 format,
 * or belongs to another vault. */
#define TITAN_VAULT_ERROR_INVALID_RECOVERY_KEY -13
/* titan_vault_delete_directory (Cryptomator vaults): a file inside is being
 * read or written through this vault handle at this very moment, so the call
 * refused instead of waiting. What was deleted before stays deleted; repeat the
 * call later. Not an error of the storage, and nothing is damaged. */
#define TITAN_VAULT_ERROR_FILE_BUSY           -14
/* titan_vault_create_*_vault: the folder already has a vault (vault.uvf,
 * masterkey.cryptomator or vault.cryptomator). Nothing was changed. Load that
 * vault, or choose another folder. */
#define TITAN_VAULT_ERROR_VAULT_EXISTS        -15
#define TITAN_VAULT_ERROR_INTERNAL            -100

/* Name shortening threshold (name_shortening_threshold argument of
 * titan_vault_create_uvf_vault). Other allowed values: 46 and above. */
#define TITAN_VAULT_NAME_SHORTENING_RECOMMENDED 0  /* the spec's recommended 220 */
#define TITAN_VAULT_NAME_SHORTENING_OFF        -1

/* Vault format constants (return value of titan_vault_detect_vault_format) */
#define TITAN_VAULT_FORMAT_CRYPTOMATOR         0
#define TITAN_VAULT_FORMAT_UVF                 1

/* KDF method constants (kdf_method argument of titan_vault_create_uvf_vault) */
#define TITAN_VAULT_KDF_PBKDF2                 0
#define TITAN_VAULT_KDF_SCRYPT                 1

/* Open flags (open_flags argument of titan_vault_open_stream_with_flags).
 * Mirrors StorageLib.Abstractions.OpenFlags; combine with bitwise OR. */
#define TITAN_VAULT_O_RDONLY              0x0000  /* Open for read-only access */
#define TITAN_VAULT_O_WRONLY              0x0001  /* Open for write-only access */
#define TITAN_VAULT_O_RDWR                0x0002  /* Open for reading and writing */
#define TITAN_VAULT_O_CREAT               0x0040  /* Create file if it doesn't exist */
#define TITAN_VAULT_O_EXCL                0x0080  /* With O_CREAT, fail if file exists */
#define TITAN_VAULT_O_TRUNC               0x0200  /* Truncate file to zero length if it exists */
#define TITAN_VAULT_O_APPEND              0x0400  /* Open the file in append mode */

/* Seek origin constants (origin argument of titan_vault_stream_seek) */
#define TITAN_VAULT_SEEK_BEGIN                 0  /* Offset from the start of the stream */
#define TITAN_VAULT_SEEK_CURRENT               1  /* Offset from the current position */
#define TITAN_VAULT_SEEK_END                   2  /* Offset from the end of the stream */

/* Opaque handle type for vault and stream operations. */
typedef void* TitanVaultHandle;

/* =============================================================================
 * Utility
 * ========================================================================== */

/**
 * Get the TitanVault library version.
 * @return Heap-allocated, NUL-terminated UTF-8 string; free with
 *         titan_vault_free_string(). NULL on error.
 */
char* titan_vault_get_version(void);

/**
 * Get the last error message recorded on the current thread/process.
 * @return Heap-allocated, NUL-terminated UTF-8 string; free with
 *         titan_vault_free_string(). NULL on error.
 */
char* titan_vault_get_last_error(void);

/**
 * Get the code of the last call on the calling thread that failed (a negative
 * TITAN_VAULT_ERROR_* value). Valid right after a failure; calls that succeed
 * don't reset it. Use it after a function that returned NULL.
 */
int titan_vault_get_last_error_code(void);

/**
 * Detect the vault format at the specified path. A folder with only files of
 * interrupted saves of vault.uvf (vault.uvf.<32 hex>.tmp) is a UVF vault:
 * loading it completes the save, or fails with VAULT_FILE_MISSING.
 * @param vault_path_bytes  UTF-8 vault path (input).
 * @param vault_path_length Length of the vault path in bytes.
 * @return A TITAN_VAULT_FORMAT_* constant, or a negative error code
 *         (TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is no vault).
 */
int titan_vault_detect_vault_format(
    const unsigned char* vault_path_bytes,
    int vault_path_length);

/* =============================================================================
 * Cryptomator V8 Vault Operations
 * ========================================================================== */

/**
 * Create a new Cryptomator V8 vault.
 * @return TITAN_VAULT_SUCCESS or a negative error code:
 *         TITAN_VAULT_ERROR_VAULT_EXISTS if the folder already has a vault of
 *         either format, which is not changed.
 */
int titan_vault_create_cryptomator_vault(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* password_bytes,
    int password_length);

/**
 * Load an existing Cryptomator V8 vault.
 * @return Vault handle (close with titan_vault_close_vault) or NULL. Then
 *         titan_vault_get_last_error_code() gives INVALID_PASSWORD,
 *         VAULT_NOT_FOUND, ACCESS_DENIED (no permission to read the vault's
 *         files), VAULT_CORRUPTED (damaged masterkey.cryptomator), ...
 */
TitanVaultHandle titan_vault_load_cryptomator_vault(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* password_bytes,
    int password_length);

/**
 * Change a Cryptomator vault's password.
 * @return TITAN_VAULT_SUCCESS or a negative error code, the same ones as for
 *         titan_vault_load_cryptomator_vault (INVALID_PASSWORD: the old
 *         password is wrong).
 */
int titan_vault_change_cryptomator_password(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* old_password_bytes,
    int old_password_length,
    const unsigned char* new_password_bytes,
    int new_password_length);

/* =============================================================================
 * UVF Vaults (Unified Vault Format spec v2 draft; spec v1 vaults are read too)
 * ========================================================================== */

/**
 * Create a new UVF vault (spec version 2) with only the administrator.
 * Load it afterwards and store its seed digests (titan_vault_get_seed_digests).
 * @param name_shortening_threshold 0 (TITAN_VAULT_NAME_SHORTENING_RECOMMENDED)
 *        for the recommended 220 bytes, -1 (TITAN_VAULT_NAME_SHORTENING_OFF) for
 *        no shortening, otherwise at least 46. Anything else, including the
 *        "1" that TitanVault < 2.0 took as encrypt_filenames, gives
 *        TITAN_VAULT_ERROR_INVALID_PARAMETER.
 * @param kdf_method     A TITAN_VAULT_KDF_* constant for the admin password.
 * @param kdf_iterations PBKDF2 iteration count, 210000..1000000; 0 = 210000.
 *                       Ignored for scrypt (N = 2^15, r = 8, p = 1).
 * @return TITAN_VAULT_SUCCESS or a negative error code:
 *         TITAN_VAULT_ERROR_VAULT_EXISTS if the folder already has a vault of
 *         either format, and TITAN_VAULT_ERROR_VAULT_FILE_MISSING if only files
 *         of interrupted saves of one are left. Neither is changed.
 */
int titan_vault_create_uvf_vault(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* admin_password_bytes,
    int admin_password_length,
    int name_shortening_threshold,
    int kdf_method,
    int kdf_iterations);

/**
 * Load an existing UVF vault with the password of the admin or of a user.
 * @param user_id_bytes  UTF-8 user ID the password probably belongs to ("admin"
 *                       for the administrator); tried first. NULL, or any
 *                       pointer with length 0, means none: the admin is tried
 *                       first. The same holds for
 *                       titan_vault_load_uvf_vault_with_key.
 * @param seed_pins      Stored seed digests, 32 bytes each; NULL/0 = none.
 * @return Vault handle (close with titan_vault_close_vault) or NULL. Then
 *         titan_vault_get_last_error_code() gives INVALID_PASSWORD,
 *         VAULT_ROLLED_BACK, VAULT_FILE_MISSING, VAULT_CORRUPTED, ...
 */
TitanVaultHandle titan_vault_load_uvf_vault(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* user_password_bytes,
    int user_password_length,
    const unsigned char* user_id_bytes,
    int user_id_length,
    const unsigned char* seed_pins,
    int seed_pin_count);

/**
 * Load a UVF vault with a user's private key, as titan_vault_generate_user_keypair
 * wrote it. A wrong key password gives INVALID_PASSWORD.
 * @return Vault handle or NULL, as titan_vault_load_uvf_vault.
 */
TitanVaultHandle titan_vault_load_uvf_vault_with_key(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* encrypted_private_key_bytes,
    int encrypted_private_key_length,
    const unsigned char* key_password_bytes,
    int key_password_length,
    const unsigned char* user_id_bytes,
    int user_id_length,
    const unsigned char* seed_pins,
    int seed_pin_count);

/**
 * Copy the seed digests of an open UVF vault (32 bytes each) to store as pins.
 * @param buffer Caller buffer of (*count * 32) bytes; NULL to query the count.
 * @param count  In/out: capacity in digests; on return the number of digests.
 * @return TITAN_VAULT_SUCCESS; TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER with the
 *         count needed; TITAN_VAULT_ERROR_UNSUPPORTED_FORMAT for a Cryptomator
 *         vault; or another negative error code.
 */
int titan_vault_get_seed_digests(
    TitanVaultHandle vault_handle,
    unsigned char* buffer,
    int* count);

/**
 * Limit how long one read of an encrypted file in the storage below an open
 * vault may take. A read that takes longer fails (an I/O error for that file),
 * and later reads of that file fail at once until the vault is loaded again;
 * other files go on. For storages that can block a read for good, such as a
 * network mount whose server lost the file. A read that ends before the file's
 * length is an error too, with or without a limit.
 * @param milliseconds The limit; 0 turns it off (the default).
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_set_backing_read_timeout(
    TitanVaultHandle vault_handle,
    int milliseconds);

/* =============================================================================
 * UVF Users and Passwords (operate on the vault PATH; requires the admin
 * password). Every function here opens vault.uvf with the seed pins, replaces
 * it, and hands back the digests to pin from then on (see "Seed pins" above).
 * A vault that is loaded at the same time must be loaded again afterwards.
 * Other errors: TITAN_VAULT_ERROR_INVALID_PASSWORD, VAULT_ROLLED_BACK,
 * VAULT_FILE_CHANGED (another program saved meanwhile; repeat the change).
 * ========================================================================== */

/**
 * Let a user open the vault with a password. The user is a standard PBES2
 * recipient (210000 iterations), so the password also works in other UVF
 * applications that allow that many iterations.
 * A user ID has 1 to 128 bytes of UTF-8 without control characters. "admin"
 * and IDs that start with "kid:" (in any case) are reserved for the names
 * titan_vault_get_vault_users gives others: TITAN_VAULT_ERROR_INVALID_PARAMETER.
 * The same holds for titan_vault_add_user_by_public_key.
 * The user ID is stored UNENCRYPTED in vault.uvf: anyone who can read the file
 * can read it, without a password. Use a random, opaque ID (for example a
 * UUID) instead of a name or e-mail address, and let the application keep the
 * display name that belongs to it somewhere protected.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_add_user(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* admin_password_bytes,
    int admin_password_length,
    const unsigned char* new_user_id_bytes,
    int new_user_id_length,
    const unsigned char* new_user_password_bytes,
    int new_user_password_length,
    const unsigned char* seed_pins,
    int seed_pin_count,
    unsigned char** new_seed_digests,
    int* new_seed_digest_count);

/**
 * Remove a user and add a seed, which the vault uses for new files from then
 * on. Files that existed before stay readable for somebody who kept a copy of
 * the old vault.uvf. The user is named by user ID, or by the name
 * titan_vault_get_vault_users gives ("kid:" and its key ID) for a recipient
 * without user ID, such as one another application added, or for one of two with
 * the same user ID. A listed name removes only the recipient listed under it. A
 * "kid:" name from an older list still names the same recipient, even if it is
 * listed by its user ID by now.
 * The shared user ID of two recipients is not a listed name; it removes both.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_remove_user(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* admin_password_bytes,
    int admin_password_length,
    const unsigned char* user_id_to_remove_bytes,
    int user_id_to_remove_length,
    const unsigned char* seed_pins,
    int seed_pin_count,
    unsigned char** new_seed_digests,
    int* new_seed_digest_count);

/**
 * Give a password user a new password, and add a seed.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_change_uvf_user_password(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* admin_password_bytes,
    int admin_password_length,
    const unsigned char* user_id_bytes,
    int user_id_length,
    const unsigned char* new_user_password_bytes,
    int new_user_password_length,
    const unsigned char* seed_pins,
    int seed_pin_count,
    unsigned char** new_seed_digests,
    int* new_seed_digest_count);

/**
 * Change the admin password (routine change) and add a seed. All users keep
 * their access. If somebody else may know the old admin password, use
 * titan_vault_replace_compromised_uvf_admin_password instead.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_change_uvf_admin_password(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* old_password_bytes,
    int old_password_length,
    const unsigned char* new_password_bytes,
    int new_password_length,
    const unsigned char* seed_pins,
    int seed_pin_count,
    unsigned char** new_seed_digests,
    int* new_seed_digest_count);

/**
 * Change an admin password that somebody else may know: add a seed and REMOVE
 * ALL PASSWORD USERS. Whoever had the old admin password could have copied the
 * keys derived from their passwords; they have to be added again with new
 * passwords. Users with key pairs stay. Same parameters as
 * titan_vault_change_uvf_admin_password.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_replace_compromised_uvf_admin_password(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* old_password_bytes,
    int old_password_length,
    const unsigned char* new_password_bytes,
    int new_password_length,
    const unsigned char* seed_pins,
    int seed_pin_count,
    unsigned char** new_seed_digests,
    int* new_seed_digest_count);

/**
 * Rotate the vault key: add a seed, which the vault uses for new files from
 * then on, and re-wrap a fresh key for everybody. Existing files and the names
 * in existing directories keep their old keys.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_rotate_keys(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* admin_password_bytes,
    int admin_password_length,
    const unsigned char* seed_pins,
    int seed_pin_count,
    unsigned char** new_seed_digests,
    int* new_seed_digest_count);

/**
 * List who can open the vault: "admin" first, then every other recipient by
 * user ID, or as "kid:" followed by its key ID for a recipient without user ID
 * (one another application added, or one whose key ID holds a reserved ID).
 * Two recipients with the same user ID, one with a password and one with a key
 * pair, are both listed as "kid:" and their key IDs. This library never adds the
 * second one: somebody may have added it to hide behind the name of the first.
 * Control characters and backslashes in a key ID are written as \uXXXX.
 * Only the real admin is listed as "admin", and no two entries are the same:
 * no user ID is "admin" or starts with "kid:". Check this list before every
 * change: any user can write vault.uvf and add entries.
 *
 * Fills users_buffer (and, if not NULL, fingerprints_buffer at the same index)
 * with one heap-allocated string per user; free each with
 * titan_vault_free_string(). (*max_users) is set to the number of users on
 * success and on TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER. If users_buffer is NULL
 * or (*max_users) is smaller than that number, nothing is written or
 * allocated and the call returns TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER: call
 * with NULL first to ask for the size, or again with a larger array. A fingerprint identifies a user's public key (64
 * lowercase hex digits, SHA-256 of the DER SubjectPublicKeyInfo; or a 43-char
 * JWK thumbprint for a foreign key); it is NULL for the admin and password
 * users. Compare it with titan_vault_public_key_fingerprint() of the key the
 * user really has.
 * @param password_bytes Password of the admin or of any user.
 * @param max_users      In: array capacity (>= 0). Out: the number of users.
 * @return Number of users written (>= 1), TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER,
 *         or another negative error code.
 */
int titan_vault_get_vault_users(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* password_bytes,
    int password_length,
    const unsigned char* seed_pins,
    int seed_pin_count,
    char** users_buffer,
    char** fingerprints_buffer,
    int* max_users);

/* =============================================================================
 * UVF Public-Key (Asymmetric) Users
 * ========================================================================== */

/**
 * Generate a user key pair (P-384) for public-key vault membership.
 *
 * Writes the public key (SubjectPublicKeyInfo) into public_key_buffer and the
 * password-wrapped private key into private_key_buffer.
 *
 * @param public_key_buffer        Caller-allocated output buffer (may be NULL to query size).
 * @param public_key_buffer_size   In/out: input capacity, output required size (bytes).
 * @param private_key_buffer       Caller-allocated output buffer (may be NULL to query size).
 * @param private_key_buffer_size  In/out: input capacity, output required size (bytes).
 * @return TITAN_VAULT_SUCCESS; TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER if a buffer
 *         is too small (the required sizes are written back); or a negative error code.
 */
int titan_vault_generate_user_keypair(
    const unsigned char* password_bytes,
    int password_length,
    unsigned char* public_key_buffer,
    int* public_key_buffer_size,
    unsigned char* private_key_buffer,
    int* private_key_buffer_size);

/**
 * Grant a user access by their public key (SubjectPublicKeyInfo); the user's
 * password is not needed. Compare the key's fingerprint with the user first.
 * The user ID is stored UNENCRYPTED in vault.uvf, as for titan_vault_add_user:
 * use a random, opaque ID, not a name or e-mail address.
 * Seed pins and digests as in the section above.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_add_user_by_public_key(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* admin_password_bytes,
    int admin_password_length,
    const unsigned char* user_id_bytes,
    int user_id_length,
    const unsigned char* public_key_bytes,
    int public_key_length,
    const unsigned char* seed_pins,
    int seed_pin_count,
    unsigned char** new_seed_digests,
    int* new_seed_digest_count);

/**
 * The fingerprint of a P-384 public key (SubjectPublicKeyInfo), as
 * titan_vault_get_vault_users shows it: 64 lowercase hex digits.
 * @return Heap-allocated string (free with titan_vault_free_string), or NULL
 *         with TITAN_VAULT_ERROR_INVALID_PARAMETER if it is no such key.
 */
char* titan_vault_public_key_fingerprint(
    const unsigned char* public_key_bytes,
    int public_key_length);

/* =============================================================================
 * Recovery Keys (operate on the vault PATH)
 * ========================================================================== */

/**
 * Create the recovery key of the vault in a folder (UVF or Cryptomator): words
 * separated by single spaces. Anyone with it can read the vault. Every password
 * change, user removal, key rotation and recovery makes a printed UVF key
 * outdated: create a new one after each. Keys of TitanVault < 2.0 can't be read.
 * @param password_bytes Password of the admin or of any user.
 * @param seed_pins      Used for a UVF vault; NULL/0 = none.
 * @return Heap-allocated string (free with titan_vault_free_string, which
 *         overwrites it), or NULL (see titan_vault_get_last_error_code).
 */
char* titan_vault_create_recovery_key(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* password_bytes,
    int password_length,
    const unsigned char* seed_pins,
    int seed_pin_count);

/**
 * Give a UVF vault a new admin password from its recovery key, also when
 * vault.uvf is missing or damaged. Only the administrator remains; other users
 * must be added again. Nobody may use the vault meanwhile. An existing
 * vault.uvf is kept as vault.uvf.<UTC time>.<32 hex>.bak; the old passwords
 * still open such copies, so delete them once the vault works.
 * @return The NEW recovery key (the old one is outdated now: show the new one
 *         to the user), heap-allocated, free with titan_vault_free_string; or
 *         NULL: TITAN_VAULT_ERROR_INVALID_RECOVERY_KEY (typo, old format, other
 *         vault), RECOVERY_KEY_OUTDATED (nothing written), VAULT_FILE_CHANGED
 *         (repeat), or another code. Load the vault afterwards and store its
 *         seed digests.
 */
char* titan_vault_recover_uvf_vault(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* recovery_key_bytes,
    int recovery_key_length,
    const unsigned char* new_password_bytes,
    int new_password_length,
    const unsigned char* seed_pins,
    int seed_pin_count);

/* =============================================================================
 * File Operations
 *
 * The calls on a vault entry (the file, text, directory and stream calls below)
 * return their failures as these codes, and set titan_vault_get_last_error_code
 * to the same code: TITAN_VAULT_ERROR_INVALID_PARAMETER for a bad argument or
 * path; TITAN_VAULT_ERROR_VAULT_NOT_FOUND for a missing entry or parent
 * directory; TITAN_VAULT_ERROR_VAULT_CORRUPTED for a file whose header or
 * content fails authentication (a damaged file, not a storage error);
 * TITAN_VAULT_ERROR_ACCESS_DENIED if the storage refuses access; and
 * TITAN_VAULT_ERROR_INTERNAL for anything else, including storage I/O errors.
 * Each call lists the codes it adds or that matter most for it.
 * ========================================================================== */

/**
 * Read a whole file from the vault into a caller-supplied buffer.
 *
 * @param buffer      Output buffer to receive file data. Pass NULL to query the
 *                    required size (returns TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER
 *                    with the required size written to *buffer_size).
 * @param buffer_size In/out: input capacity, output the actual/required file
 *                    size in bytes.
 * @return TITAN_VAULT_SUCCESS, TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER,
 *         TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is no such file,
 *         TITAN_VAULT_ERROR_VAULT_CORRUPTED if the file is damaged, or another
 *         negative error code. On an error other than
 *         TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, *buffer_size is set to 0.
 */
int titan_vault_read_file(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length,
    unsigned char* buffer,
    int* buffer_size);

/**
 * Write a whole file to the vault (overwriting any existing file). Missing
 * parent directories are created.
 * @param buffer      File data to write (input).
 * @param buffer_size Number of bytes to write.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_write_file(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length,
    const unsigned char* buffer,
    int buffer_size);

/**
 * Check whether a file exists in the vault.
 * @return 1 if it exists, 0 if not (also when its parent directory is
 *         missing), or a negative error code.
 */
int titan_vault_file_exists(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length);

/**
 * Delete a file from the vault.
 * @return TITAN_VAULT_SUCCESS, TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is
 *         no such file, or another negative error code.
 */
int titan_vault_delete_file(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length);

/* =============================================================================
 * Text Helpers (UTF-8)
 * ========================================================================== */

/**
 * Read a text file from the vault as a UTF-8 string.
 * @return Heap-allocated, NUL-terminated UTF-8 string; free with
 *         titan_vault_free_string(). An empty file gives an allocated empty
 *         string, never NULL. NULL on error; then
 *         titan_vault_get_last_error_code() is the code, for example
 *         TITAN_VAULT_ERROR_VAULT_NOT_FOUND for a missing file or
 *         TITAN_VAULT_ERROR_VAULT_CORRUPTED for a damaged one.
 */
char* titan_vault_read_all_text(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length);

/**
 * Write a UTF-8 text string to a file in the vault (overwriting).
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_write_all_text(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length,
    const unsigned char* text_bytes,
    int text_length);

/**
 * Append a UTF-8 text string to a file in the vault.
 * @return TITAN_VAULT_SUCCESS, TITAN_VAULT_ERROR_VAULT_CORRUPTED if the
 *         existing file is damaged, or another negative error code.
 */
int titan_vault_append_all_text(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length,
    const unsigned char* text_bytes,
    int text_length);

/* =============================================================================
 * Directory Operations
 * ========================================================================== */

/**
 * Create a directory in the vault.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_create_directory(
    TitanVaultHandle vault_handle,
    const unsigned char* directory_path_bytes,
    int directory_path_length);

/**
 * Check whether a directory exists in the vault.
 * @return 1 if it exists, 0 if not (also when its parent directory is
 *         missing), or a negative error code.
 */
int titan_vault_directory_exists(
    TitanVaultHandle vault_handle,
    const unsigned char* directory_path_bytes,
    int directory_path_length);

/**
 * Delete a directory from the vault WITH EVERYTHING BELOW IT (like rm -r).
 * For rmdir semantics use titan_vault_delete_empty_directory.
 * @return TITAN_VAULT_SUCCESS; TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is
 *         no such directory; TITAN_VAULT_ERROR_FILE_BUSY (Cryptomator vaults)
 *         if a file inside is being read or written: what was deleted before
 *         stays deleted, repeat later; or another negative error code.
 */
int titan_vault_delete_directory(
    TitanVaultHandle vault_handle,
    const unsigned char* directory_path_bytes,
    int directory_path_length);

/**
 * Delete a directory only if it is empty (like rmdir), in UVF and Cryptomator
 * vaults. Entries that a listing hides count as content: sync conflict copies
 * of name-shortening sidecars, sidecars that hold anything but a complete name,
 * rejected names, other stray files and folders, and a file that is being
 * created in it at the same moment. Only the directory's own dir.uvf (dirid.c9r
 * in Cryptomator), temporary files and what an interrupted creation leaves (a
 * folder with only a temporary dir.uvf, an empty or complete sidecar) are not.
 * Don't decide emptiness from titan_vault_list_directory.
 * @return TITAN_VAULT_SUCCESS; TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY (nothing
 *         deleted); TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is no such
 *         directory; TITAN_VAULT_ERROR_INVALID_PARAMETER for the root; or
 *         another negative error code.
 */
int titan_vault_delete_empty_directory(
    TitanVaultHandle vault_handle,
    const unsigned char* directory_path_bytes,
    int directory_path_length);

/**
 * List the contents of a directory in the vault.
 *
 * On success, fills entries_buffer with one heap-allocated, NUL-terminated
 * UTF-8 string per entry; free each with titan_vault_free_string().
 * (*max_entries) is set to the number of entries on success and on
 * TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER. If (*max_entries) is smaller than that
 * number, or entries_buffer is NULL while there are entries, nothing is written
 * or allocated and the call returns TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER: call
 * with NULL first to ask for the size, or again with a larger array. The
 * directory can change between the calls, so repeat until it fits.
 *
 * @param entries_buffer Caller-allocated array of char* (output), or NULL.
 * @param max_entries    In: array capacity (>= 0). Out: the number of entries.
 * @return Number of entries written (>= 0), TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER,
 *         TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is no such directory, or
 *         another negative error code.
 */
int titan_vault_list_directory(
    TitanVaultHandle vault_handle,
    const unsigned char* directory_path_bytes,
    int directory_path_length,
    char** entries_buffer,
    int* max_entries);

/**
 * Get file information (size and last-modified time).
 * @param file_size     Out: file size in bytes (may be NULL to skip).
 * @param last_modified Out: last-modified time as a Unix timestamp in seconds
 *                       (may be NULL to skip).
 * @return TITAN_VAULT_SUCCESS, TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is
 *         no such file (also when its parent directory is missing), or another
 *         negative error code.
 */
int titan_vault_get_file_info(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length,
    int64_t* file_size,
    int64_t* last_modified);

/**
 * Get what a program that shows the vault as a drive needs about a file or
 * directory, in one call.
 * @param size         Out: file size in bytes, 0 for a directory (may be NULL).
 * @param modified     Out: last-modified time in units of 100 nanoseconds since
 *                     1970-01-01 UTC, negative before (may be NULL). 0 if the
 *                     storage does not know it, as for the vault's root.
 * @param is_directory Out: 1 for a directory, 0 for a file (may be NULL).
 * @return TITAN_VAULT_SUCCESS, TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is
 *         no such entry (also when its parent directory is missing), or another
 *         negative error code.
 */
int titan_vault_get_entry_info(
    TitanVaultHandle vault_handle,
    const unsigned char* path_bytes,
    int path_length,
    int64_t* size,
    int64_t* modified,
    int* is_directory);

/**
 * Set when a file or directory was last accessed and modified. The unit is the
 * one of titan_vault_get_entry_info; the storage may keep the times less exactly.
 * Flush a stream that writes the file first (titan_vault_stream_flush): what it
 * writes later, also when it is closed, sets the modification time to now.
 * @return TITAN_VAULT_SUCCESS; TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is no
 *         such entry; TITAN_VAULT_ERROR_INVALID_PARAMETER for a time before the
 *         year 1 or after 9999; or another negative error code.
 */
int titan_vault_set_times(
    TitanVaultHandle vault_handle,
    const unsigned char* path_bytes,
    int path_length,
    int64_t accessed,
    int64_t modified);

/**
 * Move or rename a file or directory in the vault (overwrites the destination).
 * A directory replaces an existing directory only if that one is empty, also
 * counting entries that a listing hides (as titan_vault_delete_empty_directory
 * does); otherwise nothing is changed and an error code is returned.
 * @return TITAN_VAULT_SUCCESS; TITAN_VAULT_ERROR_VAULT_NOT_FOUND if the source
 *         or the destination's parent directory is missing;
 *         TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY if the destination is a
 *         directory that is not empty; or another negative error code.
 */
int titan_vault_move(
    TitanVaultHandle vault_handle,
    const unsigned char* source_path_bytes,
    int source_path_length,
    const unsigned char* destination_path_bytes,
    int destination_path_length);

/* =============================================================================
 * Stream Operations
 * ========================================================================== */

/**
 * Open a file for reading as a stream. The stream is SEEKABLE: combine with titan_vault_stream_seek to
 * read at an arbitrary byte offset — random-access decryption, where only the chunk(s) covering the
 * requested range are decrypted.
 * @return Stream handle (close with titan_vault_close_stream) or NULL on error;
 *         then titan_vault_get_last_error_code() is the code, for example
 *         TITAN_VAULT_ERROR_VAULT_NOT_FOUND for a missing file or
 *         TITAN_VAULT_ERROR_VAULT_CORRUPTED for a damaged header.
 */
TitanVaultHandle titan_vault_open_read_stream(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length);

/**
 * Open a file for SEQUENTIAL (append-only) writing as a stream. Not seekable — for random-access
 * writes use titan_vault_open_random_write_stream instead. Replaces the file;
 * missing parent directories are created.
 * @return Stream handle (close with titan_vault_close_stream) or NULL on error;
 *         then titan_vault_get_last_error_code() is the code.
 */
TitanVaultHandle titan_vault_open_write_stream(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length);

/**
 * Open a file for chunk-aware RANDOM-ACCESS writing. The returned stream is seekable AND writable:
 * titan_vault_stream_seek to any byte offset, then titan_vault_stream_write to overwrite the bytes
 * there (the covering chunk(s) are transparently re-encrypted; surrounding data is preserved). Works
 * on both new and existing files — suitable for FUSE-style / partial-update workloads. Higher overhead
 * than titan_vault_open_write_stream. Missing parent directories are created.
 * @return Stream handle (close with titan_vault_close_stream) or NULL on error;
 *         then titan_vault_get_last_error_code() is the code, for example
 *         TITAN_VAULT_ERROR_VAULT_CORRUPTED for an existing file with a
 *         damaged header.
 */
TitanVaultHandle titan_vault_open_random_write_stream(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length);

/**
 * Open a file as a stream with specific flags, as POSIX open does:
 * O_WRONLY|O_TRUNC replaces the file; O_RDWR and an O_WRONLY without O_TRUNC
 * keep the content and write over it in place (O_TRUNC empties it first).
 * O_APPEND only places the stream at the end when it is opened; unlike POSIX,
 * a seek moves later writes elsewhere. A stream opened with O_WRONLY can also
 * be read. O_TRUNC with O_RDONLY or with O_APPEND is
 * TITAN_VAULT_ERROR_INVALID_PARAMETER.
 * @param open_flags Bitwise OR of TITAN_VAULT_O_* constants.
 * @return Stream handle (close with titan_vault_close_stream) or NULL on error;
 *         then titan_vault_get_last_error_code() is the code:
 *         TITAN_VAULT_ERROR_VAULT_NOT_FOUND for a missing file without
 *         TITAN_VAULT_O_CREAT, TITAN_VAULT_ERROR_VAULT_CORRUPTED for a file
 *         with a damaged header, or another negative error code.
 */
TitanVaultHandle titan_vault_open_stream_with_flags(
    TitanVaultHandle vault_handle,
    const unsigned char* file_path_bytes,
    int file_path_length,
    int open_flags);

/**
 * Read from a stream into a caller-supplied buffer.
 * @param buffer Output buffer of at least 'count' bytes.
 * @param count  Maximum number of bytes to read.
 * @return Number of bytes read (>= 0; 0 at end of stream),
 *         TITAN_VAULT_ERROR_VAULT_CORRUPTED if the content is damaged, or
 *         another negative error code.
 */
int titan_vault_stream_read(
    TitanVaultHandle stream_handle,
    unsigned char* buffer,
    int count);

/**
 * Write to a stream from a caller-supplied buffer.
 * @param buffer Input data buffer.
 * @param count  Number of bytes to write.
 * @return Number of bytes written (>= 0), TITAN_VAULT_ERROR_VAULT_CORRUPTED
 *         if an existing chunk it changes is damaged, or another negative
 *         error code.
 */
int titan_vault_stream_write(
    TitanVaultHandle stream_handle,
    const unsigned char* buffer,
    int count);

/**
 * Seek to a position in the stream.
 * @param offset Byte offset relative to 'origin'.
 * @param origin A TITAN_VAULT_SEEK_* constant (0 = begin, 1 = current, 2 = end).
 * @return The new absolute position (>= 0), or a negative error code.
 */
int64_t titan_vault_stream_seek(
    TitanVaultHandle stream_handle,
    int64_t offset,
    int origin);

/**
 * Get the current position in the stream.
 * @return The current position (>= 0), or a negative error code.
 */
int64_t titan_vault_stream_get_position(TitanVaultHandle stream_handle);

/**
 * Get the total length of the stream.
 * @return The stream length in bytes (>= 0), or a negative error code.
 */
int64_t titan_vault_stream_get_length(TitanVaultHandle stream_handle);

/**
 * Set the length of a writable stream.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_stream_set_length(
    TitanVaultHandle stream_handle,
    int64_t length);

/**
 * Flush any pending writes to the stream.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_stream_flush(TitanVaultHandle stream_handle);

/**
 * Close a stream and free its resources.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_close_stream(TitanVaultHandle stream_handle);

/* =============================================================================
 * Encrypted Files below an Open Vault
 *
 * For programs that work on them, such as a cache that uploads changed files. A
 * stored path begins with "/" and is relative to the folder of the vault.
 * ========================================================================== */

/**
 * Whether a stored file holds the content of a file, judged by its name alone.
 * Everything else is part of the structure (key files, files that describe
 * directories, links and long names): there must never be a second version of
 * it, and it has to be stored before the files that depend on it.
 * @return 1 for content, 0 for structure, or a negative error code.
 */
int titan_vault_is_stored_file_content(
    const unsigned char* stored_path_bytes,
    int stored_path_length);

/**
 * Find the place for another version of a file: beside it, with a mark before
 * the extension of its name ("Letter.txt" and " (copy)": "Letter (copy).txt").
 * Encrypted names are bound to their directory, so a copy under a name made up
 * in the storage would not be listed. If the new name is long, what makes it
 * readable is written now. The file itself is not touched, and whether the name
 * is taken is not checked. A name of more than 255 bytes is cut before the mark.
 * @return The stored path, heap-allocated, free with titan_vault_free_string;
 *         or NULL: TITAN_VAULT_ERROR_VAULT_NOT_FOUND if the path is no file
 *         with content of this vault, or another code.
 */
char* titan_vault_prepare_sibling(
    TitanVaultHandle vault_handle,
    const unsigned char* stored_path_bytes,
    int stored_path_length,
    const unsigned char* mark_bytes,
    int mark_length);

/**
 * Where a file is stored, whether or not it exists, and which files lead to it.
 * Who keeps a changed file for a later upload can keep those as well, and put
 * them back if somebody else deletes the directory meanwhile. Contains no
 * cleartext name.
 * @return JSON, heap-allocated, free with titan_vault_free_string; or NULL:
 *         TITAN_VAULT_ERROR_VAULT_NOT_FOUND if a directory in the path is
 *         missing, or another code.
 *         {"storedPath": "...", "nameFile": "..." or null, "folders": [
 *           {"contentPath": "...", "backupFile": "...",
 *            "nameFile": "..." or null, "directoryFile": "..."}]}
 *         nameFile holds a long encrypted name. folders has the topmost first,
 *         without the root. directoryFile points to contentPath and is written
 *         last when a directory is put back; backupFile may be missing in older
 *         Cryptomator vaults.
 */
char* titan_vault_find_stored_file(
    TitanVaultHandle vault_handle,
    const unsigned char* path_bytes,
    int path_length);

/* =============================================================================
 * Vault Handle Management
 * ========================================================================== */

/**
 * Close a vault and free its resources.
 * @return TITAN_VAULT_SUCCESS or a negative error code.
 */
int titan_vault_close_vault(TitanVaultHandle vault_handle);

/* =============================================================================
 * Memory Management
 * ========================================================================== */

/**
 * Free a string previously returned by TitanVault (get_version, get_last_error,
 * read_all_text, the recovery key functions, public_key_fingerprint, or any
 * per-entry string from list_directory / get_vault_users). The string is
 * overwritten before it is freed.
 * @param string_ptr String pointer to free (NULL is a no-op).
 */
void titan_vault_free_string(char* string_ptr);

/**
 * Free a byte buffer that TitanVault allocated (the new_seed_digests of the
 * functions that change vault.uvf).
 * @param buffer Buffer to free (NULL is a no-op).
 */
void titan_vault_free_buffer(unsigned char* buffer);

/**
 * Securely zero a memory buffer (e.g. one holding a password or key).
 * @param buffer Buffer to zero.
 * @param size   Size of the buffer in bytes.
 */
void titan_vault_secure_zero_memory(unsigned char* buffer, int size);

/* =============================================================================
 * Maintenance & Advanced Vault Operations (operate on the vault PATH;
 * the vault does not need to be open)
 * ========================================================================== */

/**
 * Back up the vault files to a target directory: masterkey.cryptomator and
 * vault.cryptomator, or vault.uvf together with any files of interrupted saves
 * of it (vault.uvf.<32 hex>.tmp), one of which can be the latest version.
 * @param overwrite_existing 1 to overwrite existing files, 0 to fail if there is
 *                           one (TITAN_VAULT_ERROR_INTERNAL).
 * @return TITAN_VAULT_SUCCESS or a negative error code:
 *         TITAN_VAULT_ERROR_VAULT_NOT_FOUND if there is no such folder or no
 *         vault in it, TITAN_VAULT_ERROR_ACCESS_DENIED
 *         only for missing permissions, TITAN_VAULT_ERROR_VAULT_CORRUPTED for a
 *         vault file that is too large to be one, or TITAN_VAULT_ERROR_INTERNAL
 *         for other errors of the disk.
 */
int titan_vault_backup_files(
    const unsigned char* vault_path_bytes,
    int vault_path_length,
    const unsigned char* backup_path_bytes,
    int backup_path_length,
    int overwrite_existing);

#ifdef __cplusplus
}
#endif

#endif /* TITAN_VAULT_H */
