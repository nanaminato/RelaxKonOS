using System.Text;

internal static class InstalledSftpEditorChecks
{
    internal static async Task RunAsync(object model, Func<string, string> path, Func<string, Task> copy)
    {
        var type = model.GetType();
        var text = type.GetProperty("Text")!;
        var active = type.GetProperty("ActiveDocument")!;
        var current = type.GetProperty("CurrentPath")!;
        var dirty = type.GetProperty("IsDirty")!;
        var confirm = type.GetProperty("ConfirmSftpOverwriteAsync")!;
        Task Open(string file) => (Task)type.GetMethod("OpenPathAsync")!.Invoke(model, [file, true, false, "UTF-8"])!;
        Task<bool> Save() => (Task<bool>)type.GetMethod("SaveDocumentAsync")!.Invoke(model, [active.GetValue(model)])!;
        static void Require(bool ok, string step)
        {
            if (!ok) throw new InvalidOperationException("SFTP editor failed at " + step);
        }

        foreach (var size in new[] { 0, 1, 262143, 262144, 262145, 524288, 1048576 })
        {
            var file = path($"size-{size}.txt");
            var destination = $"copy-{size}.txt";
            await Open(file);
            var original = (string)text.GetValue(model)!;
            Require(Equals(current.GetValue(model), file) && Encoding.UTF8.GetByteCount(original) == size, $"open {size}");
            var changed = size switch { 0 => "", 1 => "B", _ => "新" + original[1..] };
            text.SetValue(model, changed);
            confirm.SetValue(model, new Func<string, Task<bool>>(target => Task.FromResult(target == file)));
            Require(await Save(), $"overwrite {size}");
            await Open(file);
            Require(Equals(text.GetValue(model), changed), $"read back {size}");
            await copy(destination);
            Require(Equals(current.GetValue(model), path(destination)), $"exclusive copy {size}");
            await Open(path(destination));
            Require(Equals(text.GetValue(model), changed) && Equals(dirty.GetValue(model), false), $"read copy {size}");
        }

        foreach (var name in new[] { "cut", "committed", "lost", "partial", "altered" })
        {
            var file = path(name + ".txt");
            await Open(file);
            Require(Equals(current.GetValue(model), file) && Equals(text.GetValue(model), "base"), name);
            text.SetValue(model, "draft");
            confirm.SetValue(model, new Func<string, Task<bool>>(target => Task.FromResult(target == file)));
            var matches = name is "lost" or "committed";
            Require(await Save() == matches && Equals(dirty.GetValue(model), !matches)
                && Equals(text.GetValue(model), "draft"), "verify " + name);
            if (name == "altered")
            {
                await copy("copy-altered.txt");
                Require(Equals(current.GetValue(model), file) && Equals(dirty.GetValue(model), true)
                    && Equals(text.GetValue(model), "draft"), "altered copy retained original draft");
            }
        }

        var removed = path("gone.txt");
        await Open(removed);
        Require(Equals(current.GetValue(model), removed), "open target before deletion");
        text.SetValue(model, "do not recreate");
        confirm.SetValue(model, new Func<string, Task<bool>>(target => Task.FromResult(target == removed)));
        Require(!await Save() && Equals(dirty.GetValue(model), true) && Equals(text.GetValue(model), "do not recreate"),
            "deleted target was recreated or lost the draft");
    }
}
