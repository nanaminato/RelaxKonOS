using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class LinuxUserFileOperations
{
    private static string NormalizePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return Path.GetPathRoot(fullPath) == fullPath
            ? fullPath
            : Path.TrimEndingDirectorySeparator(fullPath);
    }
    private static bool SamePath(string left, string right) => string.Equals(
        NormalizePath(left), NormalizePath(right), StringComparison.Ordinal);
    private static bool ContainsPath(string parent, string child)
    {
        var normalizedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        var normalizedChild = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
        return normalizedChild.StartsWith(normalizedParent + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static SafeFileHandle OpenDirectoryHandle(string path)
    {
        if (AllowedRoots.Value is { } scopedRoots)
            return scopedRoots.OpenDirectory(path);
        return OpenDirectoryHandleUnrestricted(path);
    }

    private static SafeFileHandle OpenDirectoryHandleUnrestricted(string path)
    {
        var descriptor = open(path, OpenReadOnly | OpenDirectory | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution parent directory")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle DuplicateHandle(SafeFileHandle handle)
    {
        var descriptor = dup(Descriptor(handle));
        return descriptor < 0
            ? throw NativeIoException("Could not duplicate a user-execution directory handle")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenDirectoryHandleAt(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name,
            OpenReadOnly | OpenDirectory | OpenNoFollow | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution transaction directory")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenDirectoryHandleAtFollowing(SafeFileHandle parent, string name)
    {
        if (TryOpenDirectoryHandleAt(parent, name, noFollow: false, out var handle)) return handle;
        throw NativeIoException("Could not open a user-execution directory");
    }

    private static bool TryOpenDirectoryHandleAt(SafeFileHandle parent, string name, bool noFollow,
        out SafeFileHandle handle)
    {
        var flags = OpenReadOnly | OpenDirectory | OpenCloseOnExec;
        if (noFollow) flags |= OpenNoFollow;
        var descriptor = openat(Descriptor(parent), name, flags);
        if (descriptor >= 0)
        {
            handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
            return true;
        }
        var error = Marshal.GetLastPInvokeError();
        handle = null!;
        if (error == 2) return false;
        // Do not collapse EACCES/EPERM into IOException here.  This is a normal path for a
        // host administrator entering a protected directory, and it must reach the routing
        // boundary as AccessDenied rather than being mistaken for a conflict.
        throw NativeException("Could not open a user-execution directory", error);
    }

    private static SafeFileHandle OpenFileHandleAt(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name,
            OpenReadOnly | OpenNoFollow | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution source file")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenFileHandleAtFollowing(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name, OpenReadOnly | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution file")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenFileWithinRoot(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name, OpenReadOnly | OpenNoFollow | OpenCloseOnExec);
        if (descriptor >= 0) return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        var error = Marshal.GetLastPInvokeError();
        if (error is 20 or 40) throw new UnauthorizedAccessException("A symbolic link cannot be read through a privileged file root.");
        throw NativeException("Could not open a privileged file", error);
    }

    private static SafeFileHandle OpenPathHandleAtFollowing(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name, OpenPathOnly | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution path")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenPathWithinRoot(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name, OpenPathOnly | OpenNoFollow | OpenCloseOnExec);
        if (descriptor >= 0) return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        var error = Marshal.GetLastPInvokeError();
        if (error is 20 or 40) throw new UnauthorizedAccessException("A symbolic link cannot be changed through a privileged file root.");
        throw NativeException("Could not open a privileged path", error);
    }

    private static SafeFileHandle OpenParentDirectory(string path, out string name)
    {
        path = NormalizePath(path);
        if (AllowedRoots.Value is { } scopedRoots)
            return scopedRoots.OpenParent(path, out name);
        var parent = Path.GetDirectoryName(path);
        name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
            throw new ArgumentException("A filesystem root cannot be used for this operation.", nameof(path));
        return OpenDirectoryHandle(parent);
    }

    private static PathReference OpenPathReference(string path)
    {
        var handle = OpenParentDirectory(path, out var name);
        try
        {
            var stat = StatAt(handle, name);
            if (AllowedRoots.Value is not null && IsSymbolicLink(stat))
                throw new UnauthorizedAccessException("A symbolic link cannot be used through a privileged file root.");
            return new PathReference(handle, name, stat);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private sealed class AllowedRootRestore(AllowedRootScope? previous, AllowedRootScope scope) : IDisposable
    {
        public void Dispose()
        {
            if (AllowedRoots.Value == scope) AllowedRoots.Value = previous;
            scope.Dispose();
        }
    }

    /// <summary>Per-request capability roots held open for the lifetime of a privileged operation.</summary>
    private sealed class AllowedRootScope : IDisposable
    {
        private readonly Root[] _roots;

        public AllowedRootScope(IReadOnlyList<string> configuredRoots)
        {
            var paths = configuredRoots
                .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                .Select(NormalizePath)
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(path => path.Length)
                .ToArray();
            if (paths.Length == 0) throw new UnauthorizedAccessException("No privileged file root is configured.");
            var opened = new List<Root>(paths.Length);
            try
            {
                foreach (var path in paths) opened.Add(new Root(path, OpenAbsoluteDirectoryNoFollow(path)));
                _roots = opened.ToArray();
            }
            catch
            {
                foreach (var root in opened) root.Handle.Dispose();
                throw;
            }
        }

        public SafeFileHandle OpenParent(string path, out string name)
        {
            var (root, components) = Split(path);
            if (components.Length == 0)
                throw new UnauthorizedAccessException("The configured file root itself is not mutable.");
            name = components[^1];
            var current = DuplicateHandle(root.Handle);
            try
            {
                for (var index = 0; index < components.Length - 1; index++)
                {
                    var next = OpenDirectoryWithinRoot(current, components[index]);
                    current.Dispose();
                    current = next;
                }
                return current;
            }
            catch
            {
                current.Dispose();
                throw;
            }
        }

        public SafeFileHandle OpenDirectory(string path)
        {
            var (root, components) = Split(path);
            var current = DuplicateHandle(root.Handle);
            try
            {
                foreach (var component in components)
                {
                    var next = OpenDirectoryWithinRoot(current, component);
                    current.Dispose();
                    current = next;
                }
                return current;
            }
            catch
            {
                current.Dispose();
                throw;
            }
        }

        public bool CreateDirectory(string path)
        {
            var (root, components) = Split(path);
            if (components.Length == 0) return true;
            var current = DuplicateHandle(root.Handle);
            var created = false;
            try
            {
                foreach (var component in components)
                {
                    SafeFileHandle next;
                    if (!TryOpenDirectoryWithinRoot(current, component, out next))
                    {
                        if (mkdirat(Descriptor(current), component, Convert.ToUInt32("777", 8)) != 0)
                        {
                            var error = Marshal.GetLastPInvokeError();
                            if (error != 17)
                                throw NativeException("Could not create a privileged directory", error);
                            next = OpenDirectoryWithinRoot(current, component);
                        }
                        else
                        {
                            created = true;
                            next = OpenDirectoryWithinRoot(current, component);
                        }
                    }
                    current.Dispose();
                    current = next;
                }
                return true;
            }
            catch (UnauthorizedAccessException error) when (created)
            {
                throw new IOException("Directory creation stopped after a parent was created.", error);
            }
            finally { current.Dispose(); }
        }

        private (Root Root, string[] Components) Split(string path)
        {
            path = NormalizePath(path);
            var root = _roots.FirstOrDefault(candidate => IsWithinRoot(path, candidate.Path));
            if (root is null) throw new UnauthorizedAccessException("Path is outside the configured privileged roots.");
            var relative = Path.GetRelativePath(root.Path, path);
            if (relative == ".") return (root, []);
            if (relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative == "..") throw new UnauthorizedAccessException("Path is outside the configured privileged root.");
            return (root, relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries));
        }

        public void Dispose()
        {
            foreach (var root in _roots) root.Handle.Dispose();
        }

        private static bool IsWithinRoot(string path, string root)
            => path == root || path.StartsWith(root == Path.DirectorySeparatorChar.ToString()
                ? root : root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private sealed class Root(string path, SafeFileHandle handle)
    {
        public string Path { get; } = path;
        public SafeFileHandle Handle { get; } = handle;
    }

    private static SafeFileHandle OpenAbsoluteDirectoryNoFollow(string path)
    {
        path = NormalizePath(path);
        var filesystemRoot = Path.GetPathRoot(path)
            ?? throw new ArgumentException("An absolute path is required.", nameof(path));
        var current = OpenDirectoryHandleUnrestricted(filesystemRoot);
        try
        {
            foreach (var component in path[filesystemRoot.Length..].Split(Path.DirectorySeparatorChar,
                         StringSplitOptions.RemoveEmptyEntries))
            {
                var next = OpenDirectoryWithinRoot(current, component);
                current.Dispose();
                current = next;
            }
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenDirectoryWithinRoot(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name,
            OpenReadOnly | OpenDirectory | OpenNoFollow | OpenCloseOnExec);
        if (descriptor >= 0) return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        var error = Marshal.GetLastPInvokeError();
        // O_NOFOLLOW commonly surfaces a swapped symlink as ELOOP, while O_DIRECTORY can
        // surface it as ENOTDIR. Both mean the path has left the descriptor-anchored directory
        // chain and must be a policy denial, not a retryable filesystem conflict.
        if (error is 20 or 40) throw new UnauthorizedAccessException("A privileged path component is not a real directory.");
        throw NativeException("Could not open a privileged directory", error);
    }

    private static bool TryOpenDirectoryWithinRoot(SafeFileHandle parent, string name,
        out SafeFileHandle handle)
    {
        var descriptor = openat(Descriptor(parent), name,
            OpenReadOnly | OpenDirectory | OpenNoFollow | OpenCloseOnExec);
        if (descriptor >= 0)
        {
            handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
            return true;
        }
        var error = Marshal.GetLastPInvokeError();
        handle = null!;
        switch (error)
        {
            case 2:
                return false;
            case 20 or 40:
                throw new UnauthorizedAccessException("A privileged path component is not a real directory.");
            default:
                throw NativeException("Could not open a privileged directory", error);
        }
    }

    private sealed class PathReference(SafeFileHandle parentHandle, string name, StatxBuffer stat)
        : IDisposable
    {
        public SafeFileHandle ParentHandle { get; } = parentHandle;
        public string Name { get; } = name;
        public StatxBuffer Stat { get; } = stat;
        public void Dispose() => ParentHandle.Dispose();
    }

}
