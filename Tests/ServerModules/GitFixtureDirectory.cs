internal sealed class GitFixtureDirectory : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rk-git-plain-" + Guid.NewGuid().ToString("N")));
    internal string Root => _directory.FullName;
    public void Dispose()
    {
        foreach (var file in _directory.EnumerateFiles("*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            file.Attributes &= ~FileAttributes.ReadOnly;
        _directory.Delete(recursive: true);
    }
}
