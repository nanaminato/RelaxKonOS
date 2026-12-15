using System.Text;
using System.Text.Json;
using RelaxKonOS.Server.Docker;

internal static class ComposeInputInspectionChecks
{
    internal static void Run()
    {
        const string valid = """
            services:
              api:
                image: app:1
                profiles: [web]
                environment:
                  TOKEN: ${SECRET}
                volumes: [data:/data:ro]
                ports: ["8080:80"]
            volumes:
              data: {}
            """;
        ComposeInputReport Check(string definition, string env = "SECRET=private-value", params string[] profiles) =>
            ComposeInputInspection.Inspect(new("/private-root", profiles,
                [new("base.yml", false, Encoding.UTF8.GetBytes(definition)),
                 new("env", true, Encoding.UTF8.GetBytes(env))], "revision"), default);
        var ok = Check(valid, "SECRET=private-value", "web");
        TestAssert.Assert(ok.CanRender && ok.SourceRevision == "revision" &&
            !JsonSerializer.Serialize(ok).Contains("private"), "Explicit variables and declared profiles rejected");
        foreach (var (input, reason) in new (ComposeInputReport, string)[]
        {
            (Check(valid, ""), "variable_missing"),
            (Check(valid, "SECRET=x\nSECRET=y"), "environment_ambiguous"),
            (Check(valid, "SECRET=x\nCOMPOSE_FILE=/private"), "environment_control_reserved"),
            (Check(valid, "SECRET=x\nhome=override"), "environment_control_reserved"),
            (Check(valid, "SECRET=$HOME"), "environment_syntax_unverified"),
            (Check(valid, "SECRET=value", "absent"), "profile_unverified"),
            (Check(valid.Replace("${SECRET}", "${SECRET:-default}")), "interpolation_unverified"),
            (Check(valid.Replace("${SECRET}", "null")), "ambient_environment"),
            (Check(valid.Replace("data:/data", "../data:/data")), "mount_unverified"),
            (Check(valid.Replace("data: {}", "data: {external: true}")), "resource_ownership_unverified"),
            (Check("include: [other.yml]"), "external_input_unverified"),
            (Check("services: {api: {env_file: /private}}"), "external_input_unverified"),
            (Check("services: {api: {environment: [SECRET]}}"), "ambient_environment"),
            (Check("services: {api: {build: .}}"), "build_context_unverified"),
            (Check("services: {api: {privileged: true}}"), "unsupported_service_option"),
            (Check("services: {api: &ref {image: app:1}, other: *ref}"), "compose_input_invalid"),
            (Check("services: {api: {image: a, image: b}}"), "compose_input_invalid"),
            (Check(valid + "\n---\n" + valid), "compose_input_invalid"),
            (Check(new string('[', 33) + new string(']', 33)), "compose_input_invalid")
        })
            TestAssert.Assert(!input.CanRender && input.Issues.Contains(reason) &&
                !JsonSerializer.Serialize(input).Contains("private"), "Unsafe Compose input admitted: " + reason);
        Console.WriteLine("PASS Compose bounded YAML, explicit variables, missing profiles, external inputs and unsafe mounts.");
    }
}
