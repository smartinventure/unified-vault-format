using UvfLib.Master.Exports;

namespace UvfLib.Tests.integration
{
    /// <summary>The exports that edit vault.uvf, in the form <see cref="AbiCalls.Edit(AbiCalls.EditFunction, byte[], string[])"/> takes.</summary>
    internal static unsafe class AbiEdits
    {
        /// <summary>path, admin password.</summary>
        public static readonly AbiCalls.EditFunction RotateKeys = (p, l, pins, n, d, c) =>
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte**, int*, int> f = &TitanVaultExports.RotateVaultKeys;
            return f(p[0], l[0], p[1], l[1], pins, n, d, c);
        };

        /// <summary>path, admin password, user, user password.</summary>
        public static readonly AbiCalls.EditFunction AddUser = (p, l, pins, n, d, c) =>
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, byte*, int, byte**, int*, int> f = &TitanVaultExports.AddUserToVault;
            return f(p[0], l[0], p[1], l[1], p[2], l[2], p[3], l[3], pins, n, d, c);
        };

        /// <summary>path, admin password, user, public key (SubjectPublicKeyInfo).</summary>
        public static readonly AbiCalls.EditFunction AddUserByPublicKey = (p, l, pins, n, d, c) =>
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, byte*, int, byte**, int*, int> f = &TitanVaultExports.AddUserByPublicKey;
            return f(p[0], l[0], p[1], l[1], p[2], l[2], p[3], l[3], pins, n, d, c);
        };

        /// <summary>path, admin password, user.</summary>
        public static readonly AbiCalls.EditFunction RemoveUser = (p, l, pins, n, d, c) =>
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, byte**, int*, int> f = &TitanVaultExports.RemoveUserFromVault;
            return f(p[0], l[0], p[1], l[1], p[2], l[2], pins, n, d, c);
        };

        /// <summary>path, admin password, new admin password.</summary>
        public static readonly AbiCalls.EditFunction ChangeAdminPassword = (p, l, pins, n, d, c) =>
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, byte**, int*, int> f = &TitanVaultExports.ChangeUvfAdminPassword;
            return f(p[0], l[0], p[1], l[1], p[2], l[2], pins, n, d, c);
        };

        /// <summary>path, admin password, new admin password.</summary>
        public static readonly AbiCalls.EditFunction ReplaceCompromisedAdminPassword = (p, l, pins, n, d, c) =>
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, byte**, int*, int> f = &TitanVaultExports.ReplaceCompromisedUvfAdminPassword;
            return f(p[0], l[0], p[1], l[1], p[2], l[2], pins, n, d, c);
        };

        /// <summary>path, admin password, user, new user password.</summary>
        public static readonly AbiCalls.EditFunction ChangeUserPassword = (p, l, pins, n, d, c) =>
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, byte*, int, byte**, int*, int> f = &TitanVaultExports.ChangeUvfUserPassword;
            return f(p[0], l[0], p[1], l[1], p[2], l[2], p[3], l[3], pins, n, d, c);
        };
    }
}
