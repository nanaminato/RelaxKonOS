namespace RelaxKonOS.Server.FileServices;

// The platform reader owns path resolution, grants, physical identity, bounded IO and revision checks.
// Never resolve a relative include against the Server working directory.
internal sealed record SambaInput(string Identity, string Revision, ReadOnlyMemory<byte> Bytes);
internal interface ISambaSource
{
    SambaInput? Read(SambaInput? parent, string location, int remainingBytes, CancellationToken ct);
    bool Unchanged(SambaInput file, CancellationToken ct);
}

internal sealed record SambaExpansion(SambaInput Input, SambaDocument Document, int? Parent,
    SambaLine? Include, string InitialSection, bool Dedicated, string Location);
internal sealed record SambaAssignment(int Expansion, string Section, SambaLine Line);

internal sealed record SambaSourceGraph(IReadOnlyList<SambaExpansion> Files,
    IReadOnlyList<string> Sections, IReadOnlyList<SambaAssignment> Assignments, IReadOnlySet<string> Gaps)
{
    internal string Revision()
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        void Number(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            hash.AppendData(bytes);
        }
        void Text(string value)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(value);
            Number(bytes.Length);
            hash.AppendData(bytes);
        }
        Text("samba-graph-3");
        Number(Files.Count);
        foreach (var file in Files)
        {
            Text(file.Location);
            Text(file.Input.Identity);
            Text(file.Input.Revision);
            Number(file.Parent ?? -1);
            Number(file.Include?.Start ?? -1);
            Text(file.InitialSection);
            Number(file.Dedicated ? 1 : 0);
            Number(file.Document.Original.Length);
            hash.AppendData(file.Document.Original.Span);
        }
        Number(Gaps.Count);
        foreach (var gap in Gaps.Order(StringComparer.Ordinal)) Text(gap);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static SambaSourceGraph Read(ISambaSource source, string entry, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        var files = new List<SambaExpansion>();
        var sections = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assignments = new List<SambaAssignment>();
        var gaps = new HashSet<string>();
        var stack = new HashSet<string>(StringComparer.Ordinal);
        var section = "global";
        var remaining = 16 * 1024 * 1024;
        var attempts = 0;
        var lines = 0;

        try
        {
            Expand(null, null, entry);
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (!source.Unchanged(file.Input, token)) gaps.Add("changed");
            }
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            gaps.Add("timeout");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Text.DecoderFallbackException)
        {
            gaps.Add("unreadable");
        }
        ct.ThrowIfCancellationRequested();
        return new(files, sections, assignments, gaps);

        void Gap(string code)
        {
            gaps.Add(code);
            // An unexpanded include could have switched section. Resume attribution
            // only at an explicit header, never attach following keys to the prior share.
            section = "";
        }

        void Expand(int? parent, SambaLine? include, string location)
        {
            token.ThrowIfCancellationRequested();
            if (stack.Count >= 32 || ++attempts > 512)
            {
                Gap("limit");
                return;
            }
            SambaInput? input;
            try { input = source.Read(parent.HasValue ? files[parent.Value].Input : null, location, remaining, token); }
            catch (Exception e) when (parent.HasValue && e is IOException or UnauthorizedAccessException
                or InvalidDataException or System.Text.DecoderFallbackException)
            {
                token.ThrowIfCancellationRequested();
                Gap("include_unreadable");
                return;
            }
            if (input is null || string.IsNullOrWhiteSpace(input.Identity) || string.IsNullOrWhiteSpace(input.Revision))
            {
                Gap("unresolved");
                return;
            }
            if (input.Bytes.Length > remaining)
            {
                Gap("limit");
                return;
            }
            remaining -= input.Bytes.Length;
            if (!stack.Add(input.Identity))
            {
                Gap("cycle");
                return;
            }
            SambaDocument document;
            try { document = SambaDocument.Parse(input.Bytes.Span, token); }
            catch (Exception e) when (parent.HasValue && e is InvalidDataException or System.Text.DecoderFallbackException)
            {
                stack.Remove(input.Identity);
                token.ThrowIfCancellationRequested();
                Gap("include_unreadable");
                return;
            }
            var index = files.Count;
            files.Add(new(input, document, parent, include, section, location == "/etc/samba/relaxkonos.conf", location));
            foreach (var line in document.Lines)
            {
                token.ThrowIfCancellationRequested();
                if (++lines > 100_000)
                {
                    Gap("limit");
                    break;
                }
                if (line.Kind == SambaLineKind.Trivia) continue;
                if (line.Kind == SambaLineKind.Unknown)
                {
                    gaps.Add("syntax");
                    continue;
                }
                if (line.Kind == SambaLineKind.Section)
                {
                    section = line.Value;
                    if (section.Equals("global", StringComparison.OrdinalIgnoreCase)) continue;
                    sections.Add(section);
                    if (!names.Add(section)) gaps.Add("duplicate");
                    if (section.Contains('%') || section.Equals("homes", StringComparison.OrdinalIgnoreCase)
                        || section.Equals("printers", StringComparison.OrdinalIgnoreCase)) gaps.Add("dynamic");
                    continue;
                }
                if (section.Length != 0) assignments.Add(new(index, section, line));
                if (line.Value.Contains('%')) gaps.Add("dynamic");
                switch (line.Parameter)
                {
                    case "include":
                        if (line.Value.Length == 0 || line.Continued || line.Value.IndexOfAny(['%', '*', '?', '"', '\'']) >= 0 ||
                            line.Value.Equals("registry", StringComparison.OrdinalIgnoreCase))
                            Gap("nonstatic_include");
                        else Expand(index, line, line.Value);
                        break;
                    case "copy" or "configfile" or "configbackend" or "registryshares" or "usersharepath"
                        or "usersharemaxshares" or "loadprinters" or "preload" or "autoservices":
                        gaps.Add("special_source");
                        break;
                }
            }
            stack.Remove(input.Identity);
        }
    }
}
