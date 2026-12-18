using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Makes a LocalStorage treat links as a remote storage does, for which no server runs in the tests.
    /// <para>
    /// SSH: like SshStorage 2.2.1 with an OpenSSH server. SSH.NET asks the server for the real path before every call, so all
    /// of them act on the target of a link. Only a listing shows the link itself, as a small file.
    /// </para>
    /// <para>Any other type: the target appears in place of the link everywhere, as with rclone and copy_links.</para>
    /// </summary>
    public class LinkFollowingStorage : DispatchProxy
    {
        private IStorage _target = null!;
        private EnumStorageType _type;

        public static IStorage Wrap(IStorage target, EnumStorageType type)
        {
            IStorage proxy = Create<IStorage, LinkFollowingStorage>();
            var storage = (LinkFollowingStorage)(object)proxy;
            storage._target = target;
            storage._type = type;
            return proxy;
        }

        /// <summary>With slashes, as all paths here, also on Windows.</summary>
        private string Base => WithSlashes(_target.BaseFolderOrContainer).TrimEnd('/');

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            string path = args is { Length: > 0 } && args[0] is string first ? first : string.Empty;
            switch (targetMethod!.Name)
            {
                case "get_Type":
                    return _type;
                case nameof(IStorage.ReadDirAsync):
                    return Task.FromResult(List(RealPath(path)));
                case nameof(IStorage.TryGetFileInfoAsync):
                    return Task.FromResult(Path.Exists(RealPath(path)) ? Describe(path, RealPath(path)) : null);
                case nameof(IStorage.GetFileInfoAsync):
                    return Path.Exists(RealPath(path))
                        ? Task.FromResult(Describe(path, RealPath(path)))
                        : throw new FileNotFoundException("There is no such file.");
                case nameof(IStorage.DeleteAsync):
                    DeleteFile(RealPath(path));
                    return Task.CompletedTask;
                case nameof(IStorage.DeleteDirectoryAsync):
                    DeleteFolder(RealPath(path));
                    return Task.CompletedTask;
            }

            try
            {
                return targetMethod.Invoke(_target, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Throw(exception.InnerException);
                throw;
            }
        }

        private static void DeleteFile(string path)
        {
            if (Directory.Exists(path))
            {
                throw new IOException("This is a folder.");
            }

            File.Delete(path);
        }

        private void DeleteFolder(string path)
        {
            foreach (FileSystemInfo item in new DirectoryInfo(path).EnumerateFileSystemInfos().ToArray())
            {
                bool isFolder = item is DirectoryInfo && (item.LinkTarget is null || _type != EnumStorageType.SSH);
                string real = Resolve(item.FullName);
                if (isFolder)
                {
                    DeleteFolder(real);
                }
                else
                {
                    DeleteFile(real);
                }
            }

            Directory.Delete(path);
        }

        private IEnumerable<FileObject> List(string folder)
        {
            folder = WithSlashes(folder);
            if (_type == EnumStorageType.SSH && !(folder + "/").StartsWith(Base + "/", StringComparison.Ordinal))
            {
                throw new ArgumentException("The SFTP path is outside the configured base folder.");
            }

            return new DirectoryInfo(folder).EnumerateFileSystemInfos().Select(item =>
            {
                string listedPath = folder[Math.Min(Base.Length, folder.Length)..] + "/" + item.Name;
                return item.LinkTarget is { } target && _type == EnumStorageType.SSH
                    ? new FileObject(listedPath) { Filename = item.Name, RealPath = listedPath, Size = target.Length, LastModified = item.LastWriteTime }
                    : Describe(listedPath, Resolve(item.FullName));
            }).ToArray();
        }

        private static FileObject Describe(string path, string realPath) => new(path)
        {
            Filename = Path.GetFileName(path),
            RealPath = path,
            IsDirectory = Directory.Exists(realPath),
            Size = File.Exists(realPath) ? new FileInfo(realPath).Length : 0,
            LastModified = File.GetLastWriteTime(realPath),
        };

        private string RealPath(string path) => Resolve(Base + "/" + path.Trim('/'));

        private static string Resolve(string path)
        {
            string real = Path.GetPathRoot(path)!;
            foreach (string name in WithSlashes(path[real.Length..]).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                string next = Path.Combine(real, name);
                var info = new DirectoryInfo(next);
                real = info.LinkTarget is null ? next : info.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
            }

            return real;
        }

        private static string WithSlashes(string path) => path.Replace(Path.DirectorySeparatorChar, '/');
    }
}
