using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;

/// <summary>Isolated P2-03 inputs. No service calls, principal lookup or host ACL mutation.</summary>
internal static class SmbNativeSamples
{
    internal sealed record SambaInputs(string Main, string External, string Managed, int Start, int End);

    internal static SambaInputs CreateSamba(string root)
    {
        var main = Path.Combine(root, "smb.conf");
        var external = Path.Combine(root, "external.conf");
        var managed = Path.Combine(root, "relaxkonos.conf");
        void Create(string path, string text)
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            file.Write(Encoding.UTF8.GetBytes(text));
        }

        Create(main, "[global]\n    read only = yes\n    guest ok = no\n    include = external.conf\n");
        const string before = "# 共享样本\r\n[External]\r\n    path = /fixture/data/team\r\n" +
            "    ; comment = not active\r\n    comment = ";
        const string comment = "唯一备注";
        const string after = "\r\n    valid users = reader writer\r\n    write list = writer\r\n" +
            "    read list = reader\r\n    veto files = /private/\r\n" +
            "[Sibling]\n    path = /fixture/data-old\n    comment = 唯一备注\n";
        Create(external, before + comment + after);
        Create(Path.Combine(root, "ambiguous.conf"), before + "first\r\n    comment = " + comment + after);
        Create(managed, SambaShareConfiguration.Serialize([
            new("fixture", "Owned", "/fixture/data/owned", "managed", false, true, false,
                [new("reader", "Read"), new("writer", "ReadWrite")])]));
        Create(Path.Combine(root, "with-managed.conf"), "[global]\ninclude = external.conf\ninclude = relaxkonos.conf\n");
        Create(Path.Combine(root, "duplicate.conf"), "[global]\ninclude = external.conf\n[EXTERNAL]\npath = /fixture/other\n");
        Create(Path.Combine(root, "dynamic.conf"), "[global]\ninclude = %m.conf\n[homes]\npath = /fixture/home/%S\n");
        Create(Path.Combine(root, "cycle.conf"), "[global]\ninclude = recursive.conf\n");
        Create(Path.Combine(root, "recursive.conf"), "[global]\ninclude = cycle.conf\n");
        Create(Path.Combine(root, "empty.conf"), "[global]\nread only = yes\n");
        Create(Path.Combine(root, "missing.conf"), "[global]\ninclude = not-present.conf\n");
        Create(Path.Combine(root, "overlap.conf"),
            "[Equal]\npath = /fixture/data\n[Parent]\npath = /fixture\n[Child]\npath = /fixture/data/sub\n" +
            "[Prefix]\npath = /fixture/data-copy\n[Hidden$]\npath = /fixture/data/hidden\n");
        return new(main, external, managed, Encoding.UTF8.GetByteCount(before), Encoding.UTF8.GetByteCount(before + comment));
    }

    private sealed class MemorySource(Dictionary<string, byte[]> files) : ISambaSource
    {
        public bool Stable = true;
        public SambaInput? Read(SambaInput? parent, string location, int remainingBytes, CancellationToken ct)
            => location == "denied.conf" ? throw new UnauthorizedAccessException("private failure") :
                files.TryGetValue(location, out var bytes) ? new(location, "fixture", bytes) : null;
        public bool Unchanged(SambaInput file, CancellationToken ct) => Stable;
    }

    private static void CheckServiceEntry()
    {
        const string unit = "Id=smbd.service\nLoadState=loaded\nNeedDaemonReload=no\nMainPID=42\n" +
            "ActiveState=active\nSubState=running\nInvocationID=12345678123456781234567812345678\n" +
            "ExecStart={ path=/usr/sbin/smbd ; argv[]=/usr/sbin/smbd -F -s /etc/samba/custom.conf ; ignore_errors=no ; }\n";
        static string[] Arguments(int pid) => pid == 42 ?
            ["/usr/sbin/smbd", "--foreground", "--configfile=/etc/samba/custom.conf"] : throw new Exception();
        TestAssert.Assert(SambaServiceEntry.Parse(unit, Arguments).Configuration == "/etc/samba/custom.conf",
            "Explicit service entry was ignored.");
        var defaultUnit = unit.Replace(" -s /etc/samba/custom.conf", " $SMBDOPTIONS");
        var compiled = SambaServiceEntry.BuildDefault("Paths:\n  CONFIGFILE: /etc/samba/smb.conf\n");
        TestAssert.Assert(SambaServiceEntry.Parse(defaultUnit, _ => ["/usr/sbin/smbd", "-F"], compiled).Configuration
            == "/etc/samba/smb.conf" && SambaServiceEntry.BuildDefault("CONFIGFILE: /other.conf") == null,
            "Unverified compiled defaults authorized discovery.");
        var stopped = unit.Replace("MainPID=42", "MainPID=0").Replace("=active", "=inactive").Replace("=running", "=dead");
        TestAssert.Assert(SambaServiceEntry.Parse(stopped, _ => throw new Exception()).Pid == 0,
            "Stopped service attempted a process read.");
        foreach (var rejected in new[] { unit.Replace("custom.conf", "different.conf"),
            unit.Replace(" -F ", " -s /etc/samba/other.conf "), unit.Replace("path=/usr/sbin/smbd", "path=/wrapper"),
            unit.Replace("Reload=no", "Reload=yes"), stopped.Replace(" -F ", " $SMBDOPTIONS "),
            unit.Replace("/etc/samba/custom.conf", "relative.conf") })
        {
            try { SambaServiceEntry.Parse(rejected, Arguments); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Ambiguous service entry accepted.");
        }
        TestAssert.Assert(SambaDiskSource.Allowed("/etc/samba/includes/team.conf") &&
            !new[] { "/etc/samba/../secrets.conf", "/etc/samba2/team.conf", "team.conf",
                "/etc/samba//team.conf", "/etc/samba/%m.conf", "/etc/samba/passdb.tdb" }.Any(SambaDiskSource.Allowed),
            "Configuration allowlist accepted an untrusted location.");
    }

    [SupportedOSPlatform("linux")]
    internal static async Task CheckTestparmAsync()
    {
        const string root = "/etc/samba/fixture-main.conf";
        const string child = "/etc/samba/fixture-child.conf";
        var files = new Dictionary<string, byte[]>
        {
            [root] = Encoding.UTF8.GetBytes("[global]\ninclude = " + child + "\n"),
            [child] = "[example]\npath = /tmp\nread only = yes\ncomment = original\n"u8.ToArray()
        };
        var service = new SambaServiceEntry(root, 0, "", "fixture");
        SambaCandidateTree Build()
        {
            var graph = SambaSourceGraph.Read(new MemorySource(files), root, default);
            return SambaCandidateTree.Plan(graph, service, "example", "updated", null, default)
                ?? throw new InvalidOperationException("Static candidate rejected.");
        }
        var valid = Build();
        TestAssert.Assert(await SambaTestparm.CandidateAsync(valid.Candidate, default),
            "testparm did not accept a complete, isolated candidate.");
        files[child] = "[global]\nsecurity = invalid-fixture-mode\n[example]\npath = /tmp\ncomment = original\n"u8.ToArray();
        TestAssert.Assert(!await SambaTestparm.CandidateAsync(Build().Candidate, default),
            "testparm accepted an invalid security mode in an included file.");
        Console.WriteLine("PASS Samba testparm accepted a valid candidate and rejected invalid included configuration.");
    }

    private static void CheckGraph(SambaInputs inputs)
    {
        var files = Directory.GetFiles(Path.GetDirectoryName(inputs.Main)!)
            .ToDictionary(x => Path.GetFileName(x), File.ReadAllBytes);
        var source = new MemorySource(files);
        SambaSourceGraph Read(string name) => SambaSourceGraph.Read(source, name, default);
        CheckServiceEntry();
        var graph = Read("smb.conf");
        var disk = SambaNativeObservation.Project(graph, default);
        var wire = JsonSerializer.Serialize(disk);
        var roundTrip = JsonSerializer.Deserialize<RelaxKonOS.Protocol.Common.Observation<RelaxKonOS.Protocol.FileServices.FileShareItem>>(wire)!;
        TestAssert.Assert(roundTrip.Items.Count == 2 && roundTrip.Items[0].Resource.Value is
            { Name: "External", Description: "唯一备注", Managed: false, DisplayReadOnly: true,
              DisplayEnabled: null, DisplayGuestAllowed: false } && !wire.Contains("writer") &&
            !wire.Contains("external.conf") && !wire.Contains("Owned") &&
            roundTrip.Items.All(x => !x.SharePermissionsReadable && x.Resource.Actions.All(a =>
                a.Availability == RelaxKonOS.Protocol.Common.ActionAvailability.Unknown)),
            "Native disk projection lost inherited values, exposed source data or granted management.");
        files["visible"] = "[Hidden$]\npath=/hidden\n[private]\nbrowsable=no\npath=/private\n[visible]\npath=/ok\ninclude=%m\n"u8.ToArray();
        var visible = SambaNativeObservation.Project(Read("visible"), default);
        TestAssert.Assert(visible.Items.Single().Resource.Value.Name == "visible" &&
            visible.Summary.Outcome == RelaxKonOS.Protocol.Common.ObservationOutcome.Partial,
            "Hidden shares leaked into the partial disk view.");
        TestAssert.Assert(SambaNativeObservation.Project(Read("duplicate.conf"), default).Items.All(x =>
            !x.Resource.Value.Name.Equals("external", StringComparison.OrdinalIgnoreCase)),
            "A duplicate section was treated as a unique target.");
        TestAssert.Assert(graph.Gaps.Count == 0 && graph.Files.Count == 2 &&
            graph.Sections.SequenceEqual(["External", "Sibling"]) && graph.Files[1].Parent == 0 &&
            graph.Files[1].Include?.Value == "external.conf", "Unreachable private include entered the source graph.");
        files["invalid.conf"] = [0xff, 0xff];
        foreach (var child in new[] { "denied.conf", "invalid.conf", "not-present.conf", "%m.conf" })
        {
            files["partial.conf"] = Encoding.UTF8.GetBytes(
                $"[first]\npath=/first\n[ambiguous]\ninclude={child}\npath=/misattributed\n[last]\npath=/last\n");
            var partialGraph = Read("partial.conf");
            var partialView = SambaNativeObservation.Project(partialGraph, default);
            TestAssert.Assert(partialView.Summary.Outcome == RelaxKonOS.Protocol.Common.ObservationOutcome.Partial &&
                partialView.Items.Select(x => x.Resource.Value.Name).SequenceEqual(["first", "last"]) &&
                !partialGraph.Assignments.Any(x => x.Line.Value == "/misattributed") &&
                !JsonSerializer.Serialize(partialView).Contains("private failure") &&
                SambaPropertyPatch.Plan(partialGraph, partialGraph.Revision(), "last", "note", null, default) == null,
                "An unreadable include lost a sibling, leaked details or attributed an unknown path.");
        }
        TestAssert.Assert(SambaNativeObservation.Project(Read("denied.conf"), default).Summary.Outcome ==
            RelaxKonOS.Protocol.Common.ObservationOutcome.Unavailable, "A denied root became a partial success.");
        const string dedicated = "/etc/samba/relaxkonos.conf";
        files[dedicated] = files["relaxkonos.conf"];
        files["linked"] = Encoding.UTF8.GetBytes("[global]\ninclude = " + dedicated + "\n[global]\ninclude = external.conf\n");
        var linked = Read("linked");
        var linkedView = SambaNativeObservation.Project(linked, default);
        var owned = linkedView.Items.Single(x => x.Resource.Value.Name == "Owned");
        TestAssert.Assert(owned.Ownership == RelaxKonOS.Protocol.FileServices.ShareOwnershipEvidence.DedicatedFile &&
            !owned.Resource.Value.Managed && !JsonSerializer.Serialize(linkedView).Contains(dedicated) &&
            SambaPropertyPatch.Plan(linked, linked.Revision(), "Owned", "update", null, default) == null &&
            linkedView.Items.Single(x => x.Resource.Value.Name == "External").Ownership ==
                RelaxKonOS.Protocol.FileServices.ShareOwnershipEvidence.NoRecord,
            "A dedicated source granted ownership, leaked a path or accepted an external patch.");
        files[dedicated] = "comment = injected\n"u8.ToArray();
        files["split"] = Encoding.UTF8.GetBytes("[mixed]\npath=/mixed\ninclude=" + dedicated + "\n");
        var split = Read("split");
        TestAssert.Assert(SambaNativeObservation.Project(split, default).Items.Single().Ownership ==
            RelaxKonOS.Protocol.FileServices.ShareOwnershipEvidence.Unknown &&
            SambaPropertyPatch.Plan(split, split.Revision(), "mixed", "update", null, default) == null,
            "A section split across ownership boundaries received an external patch.");
        var revision = graph.Revision();
        var patch = SambaPropertyPatch.Plan(graph, revision, "External", "new", null, default);
        var entry = new SambaServiceEntry("/etc/samba/smb.conf", 42, "instance", "smbd");
        files[entry.Configuration] = "[global]\ninclude = /etc/samba/sub.conf\n"u8.ToArray();
        files["/etc/samba/sub.conf"] = "# /etc/samba/external.conf\r\ninclude = /etc/samba/external.conf\r\n"u8.ToArray();
        files["/etc/samba/external.conf"] = files["external.conf"];
        var full = Read(entry.Configuration);
        var tree = SambaCandidateTree.Plan(full, entry, "External", "new", null, default)!;
        var nonce = Guid.NewGuid();
        var view = tree.ValidationView(nonce, default)!;
        var prefix = $"/tmp/rkos-samba-{nonce:N}/";
        TestAssert.Assert(view.Count == 3 &&
            Encoding.UTF8.GetString(view[prefix + "0000.conf"].Bytes.Span) == $"[global]\ninclude = {prefix}0001.conf\n" &&
            Encoding.UTF8.GetString(view[prefix + "0001.conf"].Bytes.Span) ==
                $"# /etc/samba/external.conf\r\ninclude = {prefix}0002.conf\r\n" &&
            view[prefix + "0002.conf"].Bytes.Span.SequenceEqual(patch!.Candidate.Span) &&
            tree.Candidate.Files[1].Input.Bytes.Span.SequenceEqual(files["/etc/samba/sub.conf"]) &&
            tree.ValidationView(Guid.Empty, default) == null &&
            SambaCandidateTree.Plan(graph, entry, "External", "new", null, default) == null &&
            SambaCandidateTree.Plan(full, entry with { Configuration = "/etc/samba/other.conf" },
                "External", "new", null, default) == null, "Isolated entry lost a nested include or rewrote live bytes.");
        var resource = SambaNativeObservation.Project(full, default, entry).Items[0].Resource;
        var query = new SmbLinuxPatchQuery(resource.Value.Id, resource.Revision!, "new", null, false);
        var proof = SambaNativeObservation.Preview(full, entry, query, default);
        var prepared = SambaNativeObservation.Prepare(full, entry, query, default, out var publication);
        var changed = full.Files.ToArray();
        changed[1] = changed[1] with { Input = changed[1].Input with { Identity = "replacement" } };
        var stale = SambaNativeObservation.Prepare(full with { Files = changed }, entry, query, default, out var rejected);
        TestAssert.Assert(prepared == proof && publication != null &&
            publication.Candidate.Files[publication.Patch.Expansion].Location == "/etc/samba/external.conf" &&
            publication.Patch.Candidate.Span.SequenceEqual(tree.Patch.Candidate.Span) &&
            stale.Blocker == "revision_changed" && rejected == null,
            "Recomputed publication did not bind the reviewed target or accepted a replacement ancestor.");
        TestAssert.Assert(proof.Blocker == null && proof.AfterHash == patch?.AfterHash && proof.ReloadRequired == true &&
            SambaNativeObservation.Preview(full, entry with { Pid = 0 }, query, default).Blocker == "revision_changed" &&
            SambaNativeObservation.Preview(full, entry, query with { TargetId = "External" }, default).AfterHash == null &&
            SambaNativeObservation.Preview(full, entry, query with { ReadOnly = false }, default).Blocker == "patch_not_isolated" &&
            !JsonSerializer.Serialize(proof).Contains("new"), "Helper preview leaked input or ignored service/target binding.");
        var raw = files["external.conf"];
        byte[] expected = [.. raw[..inputs.Start], .. "new"u8, .. raw[inputs.End..]];
        TestAssert.Assert(patch is { Expansion: 1 } && patch.Candidate.Span.SequenceEqual(expected) &&
            patch.BeforeHash == Convert.ToHexString(SHA256.HashData(raw)) &&
            patch.AfterHash == Convert.ToHexString(SHA256.HashData(expected)),
            "A description edit touched unrelated bytes or a sibling comment.");
        files["external.conf"] = expected;
        var updated = Read("smb.conf");
        TestAssert.Assert(updated.Revision() != revision &&
            SambaPropertyPatch.Plan(updated, revision, "External", "later", null, default) == null &&
            SambaPropertyPatch.Plan(updated, updated.Revision(), "External", "唯一备注", null, default)!
                .Candidate.Span.SequenceEqual(raw), "Stale graph accepted or exact rollback failed.");
        files["external.conf"] = raw;
        var ambiguous = Read("ambiguous.conf");
        TestAssert.Assert(SambaPropertyPatch.Plan(ambiguous, ambiguous.Revision(), "External", "new", null, default) == null &&
            SambaPropertyPatch.Plan(graph, revision, "External", null, false, default) == null &&
            new[] { "line\npath=/other", "%m", "trailing\\", "x # comment", "唯一备注" }.All(value =>
                SambaPropertyPatch.Plan(graph, revision, "External", value, null, default) == null),
            "Ambiguous, inherited, unsafe or empty change accepted.");
        files["two"] = "\uFEFF[team]\r\npath=/team\nWritable = YES  \r\ncomment = old\n"u8.ToArray();
        var two = Read("two");
        var both = SambaPropertyPatch.Plan(two, two.Revision(), "team", "新备注", true, default);
        TestAssert.Assert(both != null && both.Candidate.Span.SequenceEqual(
            "\uFEFF[team]\r\npath=/team\nWritable = no  \r\ncomment = 新备注\n"u8),
            "Multi-field patch lost the inverse spelling, whitespace, BOM or mixed line endings.");
        Console.WriteLine("PASS Samba conditional property patches, stale inputs and exact byte reversal.");
        var comment = graph.Assignments.Single(x => x.Section == "External" && x.Line.Parameter == "comment");
        TestAssert.Assert(comment.Expansion == 1 && comment.Line.ValueStart == inputs.Start &&
            comment.Line.ValueEnd == inputs.End && comment.Line.Value == "唯一备注", "Incorrect UTF-8 comment span.");
        TestAssert.Assert(Read("ambiguous.conf").Assignments.Count(x => x.Section == "External" &&
            x.Line.Parameter == "comment") == 2, "Duplicate assignments collapsed.");
        TestAssert.Assert(Read("cycle.conf").Gaps.Contains("cycle") && Read("missing.conf").Gaps.Contains("unresolved") &&
            Read("dynamic.conf").Gaps.Contains("dynamic") && Read("overlap.conf").Sections.Contains("Hidden$"),
            "Missing, dynamic, recursive or hidden sources misclassified.");
        files["repeat"] = "[a]\ninclude = attrs\n[b]\ninclude = attrs\n"u8.ToArray();
        files["attrs"] = "\uFEFF  Write List = one \\\r\n two \t\r\n"u8.ToArray();
        var repeated = Read("repeat");
        TestAssert.Assert(repeated.Gaps.Count == 0 && repeated.Files.Select(x => x.InitialSection)
            .SequenceEqual(["global", "a", "b"]) && repeated.Assignments.Last().Line is
            { Key: "Write List", Continued: true, Value: "one  two" }, "Repeated include lost context or continuation.");
        files["bad"] = [0xff];
        files["special"] = "[A]\ncopy = b\n[a]\ninclude = registry\n"u8.ToArray();
        files["limit"] = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("include = attrs\n", 520)));
        TestAssert.Assert(Read("bad").Gaps.Contains("unreadable") && Read("limit").Gaps.Contains("limit") &&
            Read("special").Gaps.IsSupersetOf(["duplicate", "special_source", "nonstatic_include"]),
            "Malformed, excessive or indirect sources claimed complete static coverage.");
        var fields = new SambaFields(graph);
        var inherited = fields.Get("external", SambaField.ReadOnly);
        TestAssert.Assert(inherited.Local.Count == 0 && inherited.Global.Single().Expansion == 0 &&
            inherited.ConfiguredFlag == true && fields.UniqueProperty("External", SambaField.ReadOnly) == null &&
            fields.Get("External", SambaField.Guest).ConfiguredFlag == false &&
            fields.Get("External", SambaField.ValidUsers).Resolved?.Line.Value == "reader writer" &&
            fields.Get("External", SambaField.ReadList).Resolved?.Line.Value == "reader" &&
            fields.Get("External", SambaField.WriteList).Resolved?.Line.Value == "writer" &&
            fields.Get("Sibling", SambaField.WriteList).Resolved == null &&
            fields.UniqueProperty("External", SambaField.Comment) == comment &&
            fields.UniqueProperty("External", SambaField.Path) == null, "Inherited or restricted fields became editable.");
        files["aliases"] = Encoding.UTF8.GetBytes("[global]\nread only = yes\n[A]\nWritable = YES\npublic = 0\n" +
            "[B]\nwriteable = no\nread only = yes\n[C]\nread only = unknown\n[Hidden$]\ncomment = hidden\n");
        var aliases = new SambaFields(Read("aliases"));
        TestAssert.Assert(aliases.Get("A", SambaField.ReadOnly).ConfiguredFlag == false &&
            aliases.Get("A", SambaField.Guest).ConfiguredFlag == false &&
            aliases.UniqueProperty("A", SambaField.ReadOnly)?.Line.Key == "Writable" &&
            aliases.Get("B", SambaField.ReadOnly).Local.Count == 2 &&
            aliases.Get("B", SambaField.ReadOnly).ConfiguredFlag == null &&
            aliases.UniqueProperty("B", SambaField.ReadOnly) == null &&
            aliases.UniqueProperty("C", SambaField.ReadOnly) == null &&
            aliases.UniqueProperty("Hidden$", SambaField.Comment) == null &&
            new SambaFields(Read("ambiguous.conf")).UniqueProperty("External", SambaField.Comment) == null,
            "Inverse aliases, ambiguous values or hidden sections misclassified.");
        files["attrs"] = "comment = shared\n"u8.ToArray();
        TestAssert.Assert(new SambaFields(Read("repeat")).UniqueProperty("a", SambaField.Comment) == null,
            "Editing a reused include would change multiple shares.");
        source.Stable = false;
        TestAssert.Assert(new SambaFields(Read("smb.conf")).UniqueProperty("External", SambaField.Comment) == null,
            "Changing inputs left a property editable.");
        TestAssert.Assert(Read("smb.conf").Gaps.Contains("changed"), "Source changed during read.");
        Console.WriteLine("PASS Samba source expansion, byte spans, limits and incomplete coverage.");
    }

    internal static void Check()
    {
        var root = Directory.CreateTempSubdirectory("rk-smb-");
        try
        {
            var inputs = CreateSamba(root.FullName);
            Dictionary<string, (long, string)> Snapshot() => root.EnumerateFiles().ToDictionary(f => f.Name,
                f => (f.LastWriteTimeUtc.Ticks, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName)))));
            var before = Snapshot();
            CheckGraph(inputs);
            var raw = File.ReadAllBytes(inputs.External);
            TestAssert.Assert(!File.ReadAllText(inputs.Main).Contains("relaxkonos.conf")
                && !Encoding.UTF8.GetString(raw).Contains("relaxkonos-share:"),
                "The external-only graph must not rely on the adjacent managed include.");
            var managed = SambaShareConfiguration.Parse(File.ReadAllLines(inputs.Managed), _ => true);
            TestAssert.Assert(managed.Count == 1 && managed[0].Name == "Owned", "Invalid managed comparison input.");
            var replacement = Encoding.UTF8.GetBytes("changed");
            byte[] changed = [.. raw[..inputs.Start], .. replacement, .. raw[inputs.End..]];
            var text = Encoding.UTF8.GetString(changed);
            var ambiguous = File.ReadAllText(Path.Combine(root.FullName, "ambiguous.conf"));
            TestAssert.Assert(ambiguous.Contains("comment = first\r\n    comment = 唯一备注"),
                "The duplicate-key input must be separate from the editable input.");
            TestAssert.Assert(text.Contains("; comment = not active\r\n    comment = changed\r\n")
                && text.EndsWith("comment = 唯一备注\n", StringComparison.Ordinal)
                && !text.Contains("read only") && text.Contains("veto files = /private/"),
                "The candidate must preserve comments, inherited fields and the unrelated section.");
            byte[] restored = [.. changed[..inputs.Start], .. raw[inputs.Start..inputs.End],
                .. changed[(inputs.Start + replacement.Length)..]];
            TestAssert.Assert(raw.SequenceEqual(restored), "Samba expected edit cannot be reversed byte for byte.");
            var after = Snapshot();
            TestAssert.Assert(before.Count == after.Count && before.All(pair => after[pair.Key] == pair.Value),
                "Sample reads changed the input set.");
            Console.WriteLine("PASS Samba static and managed samples, distinct and ambiguous comments and byte preservation.");
        }
        finally { root.Delete(true); }
        if (OperatingSystem.IsWindows()) CheckWindows();
        else Console.WriteLine("SKIP Windows descriptor fixtures require Windows.");
    }

    internal sealed record Share(string Name, string? Path, uint Type, string Remark, byte[]? Descriptor);

    [SupportedOSPlatform("windows")]
    internal static Share[][] WindowsPages()
    {
        var reader = new SecurityIdentifier("S-1-5-21-101-202-303-1001");
        var unknown = new SecurityIdentifier("S-1-5-21-101-202-303-1999");
        CommonAce Ace(SecurityIdentifier sid, AceQualifier action, AceFlags flags, int mask) =>
            new(flags, action, mask, sid, false, null);
        byte[] Descriptor(bool present, params CommonAce[] entries)
        {
            RawAcl? acl = null;
            if (present)
            {
                acl = new RawAcl(2, entries.Length);
                foreach (var entry in entries) acl.InsertAce(acl.Count, entry);
            }
            var raw = new RawSecurityDescriptor(present ? ControlFlags.DiscretionaryAclPresent : ControlFlags.None,
                null, null, null, acl);
            var bytes = new byte[raw.BinaryLength];
            raw.GetBinaryForm(bytes, 0);
            return bytes;
        }
        var deny = Ace(reader, AceQualifier.AccessDenied, AceFlags.None, 0x000D0156);
        var allow = Ace(reader, AceQualifier.AccessAllowed, AceFlags.None, 0x00120089);
        var inherited = Ace(unknown, AceQualifier.AccessAllowed, AceFlags.Inherited, 0x001F01FF);
        return [
            [new("External", @"D:\fixture\data\team", 0, "external", Descriptor(true, allow)),
             new("Owned", @"D:\fixture\data\owned", 0, "native",
                 WindowsSmbShareSecurity.CreateDescriptor([new(reader.Value, "Read")], false, false)),
             new("Hidden$", @"D:\fixture\data\hidden", 0, "", Descriptor(true, allow))],
            [new("Complex", @"D:\fixture", 0, "mixed", Descriptor(true, deny, allow, inherited)),
             new("Unreadable", null, 0, "", null),
             new("IPC$", null, 0x80000003, "", null)],
            [new("AbsentAcl", @"D:\fixture\data", 0, "", Descriptor(false)),
             new("EmptyAcl", @"D:\fixture\data-copy", 0, "", Descriptor(true)),
             new("D$", @"D:\", 0x80000000, "", null)]
        ];
    }

    [SupportedOSPlatform("windows")]
    private static void CheckRemarks(WindowsShareRow original, byte[] reordered)
    {
        var baseline = new WindowsShareSnapshot(original, 0, new string('A', 64), true, new(10, 20));
        var query = new SmbWindowsRemarkQuery(original.Name!,
            WindowsSmbInventory.Describe(original).Fingerprint()!, "updated");
        var current = baseline;
        var writes = new List<string>();
        var transaction = new WindowsRemarkTransaction(_ => current, Write);
        bool Write(WindowsShareSnapshot target, string value)
        {
            var row = target.Row;
            TestAssert.Assert(row.Name == original.Name && row.DirectoryIdentity == original.DirectoryIdentity, "Unexpected share target.");
            writes.Add(value);
            current = current with { Row = current.Row with { Remark = value } };
            return true;
        }

        var plan = transaction.Prepare(query)!;
        TestAssert.Assert(plan != null && writes.Count == 0 &&
            transaction.Prepare(query with { Name = "Hidden$" }) == null, "Invalid preview.");
        var evidence = new SmbWindowsRemarkEvidence(plan!.After, plan.Proof);
        var request = new PrivilegedOperationRequest(PrivilegedOperationKind.SmbApplyWindowsRemark,
            OperationId: Guid.NewGuid(), SmbWindowsRemarkWrite: new(query, evidence));
        TestAssert.Assert(transaction.Dispatch(request with { OperationId = Guid.Empty }) == null &&
            transaction.Dispatch(request with { SmbWindowsRemark = query }) == null &&
            transaction.Dispatch(request with { SmbWindowsRemarkWrite = new(query, evidence with { Proof = "wrong" }) }) == null &&
            transaction.Dispatch(request with { SmbWindowsRemarkWrite = new(query, evidence with
                { ExpectedAfterRevision = new string('F', 64) }) })?.Outcome == RemarkOutcome.Conflict &&
            writes.Count == 0, "Malformed or unbound remark write reached setter.");
        foreach (var changed in new[] {
            baseline with { Generation = default }, baseline with { Generation = new(11, 20) },
            baseline with { Generation = new(10, 21) }, baseline with { Generation = new(10, null) },
            baseline with { Flags = 1 }, baseline with { Flags = 16 }, baseline with { Healthy = false },
            baseline with { SecurityPolicy = new string('B', 64) },
            baseline with { Row = original with { Path = @"D:\other" } },
            baseline with { Row = original with { Descriptor = reordered } },
            baseline with { Row = original with { DirectoryIdentity = new string('E', 64) } },
            baseline with { Row = original with { DirectoryIdentity = null } },
            baseline with { Row = original with { Remark = "" } }
        })
        {
            current = changed;
            TestAssert.Assert(transaction.Apply(query, evidence) == RemarkOutcome.Conflict &&
                writes.Count == 0, "Changed share accepted.");
        }
        current = baseline;
        TestAssert.Assert(transaction.Dispatch(request) == new SmbWindowsRemarkReceipt(request.OperationId!.Value, evidence, RemarkOutcome.Committed) &&
            writes.SequenceEqual(["updated"]) && current.Row == (original with { Remark = "updated" }),
            "Remark mutation touched other fields.");

        RemarkOutcome Run(Func<int, WindowsShareSnapshot> read)
        {
            current = baseline;
            writes.Clear();
            int count = 0;
            return new WindowsRemarkTransaction(_ => read(++count), Write).Apply(query, evidence);
        }
        TestAssert.Assert(Run(n => n == 2 ? current with { Generation = new(11, 20) } : current)
            == RemarkOutcome.Conflict && writes.Count == 0, "Late share recreation reached remark setter.");
        TestAssert.Assert(Run(n => current with { Healthy = n < 3, Generation = n < 3 ? new(10, 20) : new(n, 20) })
            == RemarkOutcome.ReconciliationRequired && writes.Count == 1, "Remark rollback crossed a registry change.");
        TestAssert.Assert(Run(n => current with { Healthy = n is not (3 or 4) }) == RemarkOutcome.Compensated &&
            writes.SequenceEqual(["updated", original.Remark!]) && current == baseline, "Rollback failed.");
        TestAssert.Assert(Run(n => n switch
        {
            3 => current with { Healthy = false },
            4 => current with { Row = current.Row with { Remark = "third party" } },
            _ => current
        }) == RemarkOutcome.ReconciliationRequired && writes.Count == 1, "Overwrote concurrent change.");
        TestAssert.Assert(Run(n => n == 3 ? current with { Row = current.Row with { Descriptor = reordered } }
            : current) == RemarkOutcome.ReconciliationRequired && writes.Count == 1, "Ignored ACL drift.");
        TestAssert.Assert(Run(n => n == 3 ? throw new IOException() : current) ==
            RemarkOutcome.ReconciliationRequired && writes.Count == 1, "Lost acknowledged write.");
        TestAssert.Assert(new WindowsRemarkTransaction(_ => baseline, (_, _) => false).Apply(query, evidence)
            == RemarkOutcome.Unknown, "Ambiguous write incorrectly reported success.");
    }

    [SupportedOSPlatform("windows")]
    private static void CheckPermissionTransaction(WindowsShareRow original)
    {
        var baseline = new WindowsShareSnapshot(original, 0, new string('A', 64), true, new(10, 20));
        const string extra = "S-1-5-21-101-202-303-2299";
        var query = new SmbWindowsPermissionsQuery(original.Name!, WindowsSmbInventory.Describe(original).Fingerprint()!,
            [new(extra, null, FileShareAccess.Read)]);
        var current = baseline;
        var writes = 0;
        var reads = 0;
        var failedHealth = false;
        var lost = false;
        var unresolved = false;
        Func<int, WindowsShareSnapshot, WindowsShareSnapshot> alter = (_, state) => state;
        var transaction = new WindowsPermissionTransaction(_ => alter(++reads, current),
            sid => !unresolved || sid != extra, (target, bytes) =>
            {
                var row = target.Row;
                TestAssert.Assert(row == current.Row && row.Name == original.Name, "Wrong native row for permission change.");
                writes++;
                current = current with { Row = current.Row with { Descriptor = bytes }, Healthy = !failedHealth || writes == 2 };
                if (lost) throw new IOException();
                return true;
            });
        var evidence = transaction.Preview(query)!;
        TestAssert.Assert(evidence != null && writes == 0, "Windows permission preview changed state.");
        var operation = Guid.NewGuid();
        var request = new PrivilegedOperationRequest(PrivilegedOperationKind.SmbApplyWindowsPermissions,
            OperationId: operation, SmbWindowsPermissionWrite: new(query, evidence!));
        var copy = JsonSerializer.Deserialize<PrivilegedOperationRequest>(JsonSerializer.Serialize(request))!;
        TestAssert.Assert(transaction.Dispatch(copy with { SmbUsername = "unrelated" }) == null &&
            transaction.Dispatch(copy with { OperationId = Guid.Empty }) == null &&
            transaction.Dispatch(copy with { SmbWindowsPermissionWrite = new(query, evidence! with { Proof = new string('B', 64) }) })
                is { Outcome: PermissionOutcome.Conflict } && writes == 0,
            "Unexpected permission fields or mismatched proof reached the setter.");
        var receipt = transaction.Dispatch(copy);
        TestAssert.Assert(receipt == new SmbWindowsPermissionReceipt(operation, evidence!.Proof, PermissionOutcome.Committed)
            && writes == 1, "Helper permission receipt lost operation or proof.");
        PermissionOutcome Run()
        {
            current = baseline;
            writes = reads = 0;
            return transaction.Apply(query, evidence!);
        }
        TestAssert.Assert(Run() == PermissionOutcome.Committed && writes == 1 &&
            WindowsSmbInventory.Describe(current.Row).Fingerprint() == evidence!.After, "Permission readback mismatch.");
        unresolved = true;
        TestAssert.Assert(Run() == PermissionOutcome.Conflict && writes == 0, "Unresolved SID reached publication.");
        unresolved = false;
        alter = (n, state) => n == 2 ? state with { Row = state.Row with { DirectoryIdentity = new string('F', 64) } } : state;
        TestAssert.Assert(Run() == PermissionOutcome.Conflict && writes == 0, "A replaced directory received the original ACL.");
        alter = (_, state) => state with { Generation = new(10, 21) };
        TestAssert.Assert(Run() == PermissionOutcome.Conflict && writes == 0, "Old permission proof survived recreation.");
        alter = (n, state) => n == 2 ? state with { Generation = new(11, 20) } : state;
        TestAssert.Assert(Run() == PermissionOutcome.Conflict && writes == 0, "Late share recreation reached permission setter.");
        alter = (_, state) => state with { Flags = 8 };
        TestAssert.Assert(Run() == PermissionOutcome.Conflict && writes == 0, "Share flags were not bound to the proof.");
        alter = (n, state) => n == 2 ? state with { SecurityPolicy = new string('B', 64) } : state;
        TestAssert.Assert(Run() == PermissionOutcome.Conflict && writes == 0, "Policy changed just before publication.");
        alter = (n, state) => n == 3 ? state with { Row = state.Row with { Remark = "external" } } : state;
        TestAssert.Assert(Run() == PermissionOutcome.ReconciliationRequired && writes == 1, "Overwrote an external change.");
        failedHealth = true;
        alter = (n, state) => n == 4 ? state with { Generation = new(10, 21) } : state;
        TestAssert.Assert(Run() == PermissionOutcome.ReconciliationRequired && writes == 1, "Permission rollback crossed recreation.");
        alter = (_, state) => state;
        TestAssert.Assert(Run() == PermissionOutcome.Compensated && writes == 2 &&
            current.Row.Descriptor!.SequenceEqual(original.Descriptor!), "Failed to restore the exact prior descriptor.");
        alter = (n, state) => n == 4 ? state with { Row = state.Row with { Path = "different" } } : state;
        TestAssert.Assert(Run() == PermissionOutcome.ReconciliationRequired && writes == 1, "Rollback crossed path drift.");
        lost = true;
        alter = (_, state) => state;
        TestAssert.Assert(Run() == PermissionOutcome.Unknown && writes == 1, "Ambiguous setter was replayed.");
        Console.WriteLine("PASS Windows isolated permission publication, stale proof, rollback and lost acknowledgement.");
    }

    [SupportedOSPlatform("windows")]
    private static void CheckWindows()
    {
        var pages = WindowsPages();
        WindowsShareRow[] Rows(int page) => pages[page].Select(x =>
            new WindowsShareRow(x.Name, x.Path, x.Type, x.Remark, x.Descriptor, new string('D', 64))).ToArray();
        static WindowsShareGeneration Stable() => new(10, 20);
        WindowsSharePage Page(int cursor) => new(cursor < 2 ? 234 : 0, cursor + 1, Rows(cursor));
        var malformed = WindowsSmbInventory.Read(Page, Stable);
        TestAssert.Assert(!malformed.Complete && malformed.Items.Count == 5,
            "Missing ordinary share path was treated as complete or hid other readable shares.");
        var inventory = WindowsSmbInventory.Read(cursor => Page(cursor) with
            { Rows = Rows(cursor).Where(x => x.Name != "Unreadable").ToArray() }, Stable);
        TestAssert.Assert(inventory.Complete && inventory.Items.Select(x => x.Share.Name)
            .SequenceEqual(["External", "Owned", "Complex", "AbsentAcl", "EmptyAcl"]) &&
            inventory.Items[2] is { HasDeny: true, HasInherited: true } &&
            inventory.Items[3].Dacl == SmbDaclState.Absent && inventory.Items[4].Dacl == SmbDaclState.Empty,
            "Native enumeration lost ACL evidence or exposed a protected share.");
        TestAssert.Assert(inventory.Items[1].PermissionProjectionLossless &&
            inventory.Items.Skip(2).All(item => !item.PermissionProjectionLossless),
            "Only representable permissions can be offered for editing.");
        var canonical = Rows(0)[1];
        var unreadable = WindowsSmbInventory.Describe(canonical with { DirectoryIdentity = null });
        TestAssert.Assert(unreadable.Fingerprint() == null && unreadable.Share.Name == canonical.Name &&
            (unreadable with { DirectoryIdentity = "invalid" }).Fingerprint() == null,
            "A missing physical identity hid a share or allowed a revision.");
        CheckPermissionTransaction(canonical);
        var creation = new SmbManagedShareRequest("New", "New", canonical.Path!, "example", true, true, false,
            [new("S-1-5-32-544", "Read")]);
        var policy = new string('A', 64);
        var directoryIdentity = new string('D', 64);
        var generation = new WindowsShareGeneration(10, 20);
        var candidate = WindowsShareCreationPlan.Prepare(creation, policy, directoryIdentity, generation, _ => true)!;
        var changedPolicy = WindowsShareCreationPlan.Prepare(creation, new string('B', 64), directoryIdentity, generation, _ => true)!;
        var recreated = WindowsShareCreationPlan.Prepare(creation, policy, directoryIdentity, new(11, 21), _ => true)!;
        TestAssert.Assert(recreated.Evidence.Fingerprint == candidate.Evidence.Fingerprint &&
            recreated.Evidence.Proof != candidate.Evidence.Proof &&
            WindowsShareCreationPlan.Prepare(creation, policy, directoryIdentity, default, _ => true) == null,
            "Creation failed to distinguish equivalent definitions across generations.");
        Console.WriteLine("PASS Windows SMB generation invalidated creation, remark, ACL and compensation proofs.");
        TestAssert.Assert(candidate.Evidence.IsValid() && candidate.Evidence.DirectoryIdentity == directoryIdentity &&
            WindowsShareCreationPlan.Prepare(creation, policy, new string('E', 64), generation, _ => true)!.Evidence.Proof != candidate.Evidence.Proof &&
            WindowsShareCreationPlan.Prepare(creation, policy, "", generation, _ => true) == null && candidate.Evidence.Fingerprint ==
            WindowsSmbInventory.Describe(new("New", canonical.Path, 0, "example", candidate.Descriptor, directoryIdentity)).Fingerprint() &&
            WindowsShareCreationPlan.Prepare(creation, policy, new string('E', 64), generation, _ => true)!.Evidence.Fingerprint != candidate.Evidence.Fingerprint &&
            candidate.Evidence.Proof != changedPolicy.Evidence.Proof &&
            candidate.Evidence.Fingerprint == changedPolicy.Evidence.Fingerprint &&
            WindowsShareCreationPlan.Prepare(creation, policy, directoryIdentity, generation, _ => false) == null &&
            WindowsShareCreationPlan.Prepare(creation with { Permissions = [] }, policy, directoryIdentity, generation, _ => true) == null &&
            WindowsShareCreationPlan.Prepare(creation with { Enabled = false }, policy, directoryIdentity, generation, _ => true) == null &&
            WindowsShareCreationPlan.Prepare(creation with { Permissions = [creation.Permissions[0], creation.Permissions[0]] },
                policy, directoryIdentity, generation, _ => true) == null, "Exclusive creation failed to bind the ACL, policy or resolved principals.");
        var initialPermissions = WindowsSmbInventory.Describe(canonical);
        var revision = initialPermissions.Fingerprint()!;
        var reader = initialPermissions.Share.Permissions.Single().Principal;
        const string extra = "S-1-5-21-101-202-303-2299";
        var grant = new WindowsGrantChange(extra, null, FileShareAccess.Read);
        var promote = new WindowsGrantChange(reader, FileShareAccess.Read, FileShareAccess.ReadWrite);
        var plan = WindowsSharePermissionPlan.Prepare(canonical, revision, [grant, promote])!;
        var reversed = WindowsSharePermissionPlan.Prepare(canonical, revision, [promote, grant])!;
        var staged = canonical with { Descriptor = plan.Descriptor };
        var revoke = new WindowsGrantChange(extra, FileShareAccess.Read, null);
        var reduced = WindowsSharePermissionPlan.Prepare(staged, plan.ResultFingerprint, [revoke])!;
        var retained = WindowsSmbInventory.Describe(staged with { Descriptor = reduced.Descriptor });
        var native = new RawSecurityDescriptor(reduced.Descriptor, 0);
        TestAssert.Assert(BitConverter.ToInt32(reduced.Descriptor, 16) == 20 &&
            BitConverter.ToInt32(reduced.Descriptor, 4) == 20 + native.DiscretionaryAcl!.BinaryLength &&
            BitConverter.ToInt32(reduced.Descriptor, 8) == 20 + native.DiscretionaryAcl.BinaryLength + native.Owner!.BinaryLength &&
            native.Owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) && native.Group == native.Owner &&
            native.SystemAcl == null, "Share creation must predict the native 502 descriptor layout.");
        var writer = (CommonAce)native.DiscretionaryAcl![0];
        TestAssert.Assert(writer.AccessMask == (int)(FileSystemRights.Modify | FileSystemRights.Synchronize)
            && (writer.AccessMask & (int)(FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) == 0,
            "A read/write share grant must not include permission or ownership changes.");
        TestAssert.Assert(plan.Descriptor.SequenceEqual(reversed.Descriptor) &&
            retained.Share.Permissions.Single() == new FileSharePermissionDto(reader, FileShareAccess.ReadWrite) &&
            WindowsSmbInventory.Describe(canonical).Fingerprint() == revision,
            "A SID delta changed an unrelated grant, depended on input order or modified its source.");
        foreach (var invalid in new WindowsGrantChange[][] {
            [], [grant, grant], [revoke], [promote with { Before = null }], [promote with { After = null }],
            [grant with { Sid = "Everyone" }], [grant with { Sid = "S-1-5-7" }],
            [grant with { After = (FileShareAccess)99 }], [promote with { After = FileShareAccess.Read }]
        })
            TestAssert.Assert(WindowsSharePermissionPlan.Prepare(canonical, revision, invalid) == null,
                "An ambiguous, empty or stale SID change produced a plan.");
        TestAssert.Assert(WindowsSharePermissionPlan.Prepare(staged, revision, [revoke]) == null &&
            WindowsSharePermissionPlan.Prepare(Rows(1)[0], inventory.Items[2].Fingerprint()!, [grant]) == null,
            "Stale or lossy Windows permission evidence was accepted.");
        var descriptor = new RawSecurityDescriptor(canonical.Descriptor!, 0);
        var entry = (CommonAce)descriptor.DiscretionaryAcl![0];
        var originalMask = entry.AccessMask;
        void RequireReadOnly(string reason)
        {
            var bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            var evidence = WindowsSmbInventory.Describe(canonical with { Descriptor = bytes });
            TestAssert.Assert(!evidence.PermissionProjectionLossless && evidence.Dacl == SmbDaclState.Present &&
                evidence.Share.Permissions.Count > 0, reason);
        }
        entry.AccessMask = (int)FileSystemRights.FullControl;
        RequireReadOnly("Full control was silently treated as an editable data-only writer.");
        entry.AccessMask = 1;
        RequireReadOnly("A custom mask was collapsed into a writable Read grant.");
        entry.AccessMask = originalMask;
        entry.AceFlags = AceFlags.Inherited;
        RequireReadOnly("Inheritance would be lost on save.");
        entry.AceFlags = AceFlags.None;
        descriptor.DiscretionaryAcl.InsertAce(1, entry.Copy());
        RequireReadOnly("Duplicate SID grants would be merged on save.");
        descriptor.DiscretionaryAcl.RemoveAce(1);
        descriptor.Owner = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        RequireReadOnly("Permission editing would replace an unrelated owner.");
        foreach (var stale in new[] { new WindowsShareGeneration(11, 20), new(10, 21), new(10, null), default })
        {
            var stamp = Stable();
            var crossed = WindowsSmbInventory.Read(cursor =>
            {
                if (cursor == 1) stamp = stale;
                return Page(cursor);
            }, () => stamp);
            TestAssert.Assert(crossed is { Complete: false, Items.Count: 2 } &&
                crossed.Items.All(x => x.Share.Name is "Owned" or "External"), "Mixed registry generations.");
        }
        var reads = 0;
        var lost = WindowsSmbInventory.Read(Page, () => ++reads <= 2 ? Stable() : throw new IOException());
        var unavailable = WindowsSmbInventory.Read(Page, () => throw new UnauthorizedAccessException());
        var single = WindowsSmbInventory.Read(_ => new(0, 0, Rows(0)), () => default);
        var unidentified = WindowsSmbInventory.Read(_ => new(0, 0, [Rows(0)[0] with { Name = null }]), Stable);
        TestAssert.Assert(lost is { Complete: false, Items.Count: 2 } && unavailable is { Complete: false, Items.Count: 2 }
            && single is { Complete: false, Items.Count: 2 } && unidentified is { Complete: false, Items.Count: 0 },
            "Missing registry evidence or malformed disk identity authorized a complete enumeration.");
        Console.WriteLine("PASS Windows SMB pagination rejects share and security generation changes, missing evidence and malformed disk rows.");
        var interrupted = WindowsSmbInventory.Read(cursor => cursor == 0 ? new(234, 7, Rows(0)) : new(5, 0, []), Stable);
        var stalled = WindowsSmbInventory.Read(_ => new(234, 0, Rows(0)), Stable);
        var duplicate = WindowsSmbInventory.Read(_ => new(0, 0, [Rows(0)[0], Rows(0)[0] with { Name = "EXTERNAL" }]), Stable);
        var special = WindowsSmbInventory.Read(_ => new(0, 0, [Rows(0)[0] with { Type = 1 },
            Rows(0)[1] with { Descriptor = null }]), Stable);
        TestAssert.Assert(interrupted is { Complete: false, Items.Count: 2 } &&
            stalled is { Complete: false, Items.Count: 2 } && duplicate is { Complete: false, Items.Count: 1 } &&
            special is { Complete: true, Items.Count: 1 } && special.Items[0].Dacl == SmbDaclState.Unreadable,
            "Interrupted, stalled, duplicate or non-disk enumeration was unsafe.");
        var shares = pages.SelectMany(page => page).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        RawSecurityDescriptor Read(string name) => new(shares[name].Descriptor!, 0);
        TestAssert.Assert(pages.Length == 3 && shares.Count == 9 && shares["Hidden$"].Type == 0
            && shares["IPC$"].Type != 0 && shares["D$"].Path == @"D:\", "Invalid page boundary or protected input.");
        TestAssert.Assert(shares["Unreadable"].Descriptor is null && Read("AbsentAcl").DiscretionaryAcl is null
            && Read("EmptyAcl").DiscretionaryAcl is { Count: 0 }, "Missing, unreadable and empty ACL must differ.");
        var acl = Read("Complex").DiscretionaryAcl!;
        TestAssert.Assert(acl.Count == 3 && acl[0] is CommonAce { AceQualifier: AceQualifier.AccessDenied, AccessMask: 0x000D0156 }
            && acl[1] is CommonAce { AceQualifier: AceQualifier.AccessAllowed, AccessMask: 0x00120089 }
            && acl[2] is CommonAce { IsInherited: true } last && last.SecurityIdentifier.Value.EndsWith("-1999", StringComparison.Ordinal),
            "Descriptor lost original ACE order, flags, mask or synthetic SID.");
        var original = shares["Complex"];
        static byte[] Encode(RawSecurityDescriptor descriptor)
        {
            var encoded = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(encoded, 0);
            return encoded;
        }
        var reordered = Read("Complex");
        var reorderedAcl = reordered.DiscretionaryAcl!;
        var first = reorderedAcl[0];
        reorderedAcl.RemoveAce(0);
        reorderedAcl.InsertAce(1, first);
        var modified = Read("Complex");
        ((CommonAce)modified.DiscretionaryAcl![0]).AccessMask ^= 0x2;
        TestAssert.Assert(!original.Descriptor!.SequenceEqual(Encode(reordered))
            && !original.Descriptor.SequenceEqual(Encode(modified))
            && ((CommonAce)modified.DiscretionaryAcl[1]).AccessMask == 0x00120089,
            "ACE order and deny-mask changes must remain distinguishable even with the same allow grant.");
        var complex = Rows(1)[0];
        CheckRemarks(complex, Encode(reordered));
        TestAssert.Assert(inventory.Items[2].DescriptorHash != WindowsSmbInventory.Describe(complex with
            { Descriptor = Encode(reordered) }).DescriptorHash && inventory.Items[2].DescriptorHash !=
            WindowsSmbInventory.Describe(complex with { Descriptor = Encode(modified) }).DescriptorHash,
            "Native descriptor digest ignored ACE order or deny masks.");
        var remarkOnly = original with { Remark = "updated" };
        var raw = new RawSecurityDescriptor(remarkOnly.Descriptor!, 0);
        TestAssert.Assert(Encode(raw).SequenceEqual(original.Descriptor!) && remarkOnly.Path == original.Path,
            "A remark-only candidate must retain the exact descriptor and path.");
        Console.WriteLine("PASS Windows synthetic SMB pages, hidden shares and raw security descriptors.");
    }
}
