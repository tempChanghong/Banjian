using Banjian;
using Banjian.Core;
using System.Text;
using System.Text.Json;

internal static class StartupPresetChecks
{
    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "Banjian.Checks", "preset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string machineBanjian = Path.Combine(root, "banjian.json");
            string machineTools = Path.Combine(root, "npedutools.json");
            string local = Path.Combine(root, "npdownloader.json");
            var paths = new SchoolAccessPresetPaths(machineBanjian, machineTools, local);

            Write(machineBanjian, """
                {"schemaVersion":1,"backendUrl":"https://school.example","schoolName":"示例学校","schoolCode":"SCH01"}
                """);
            var machine = SchoolAccessPresetStore.ReadForStartup(paths, _ => true);
            Require(machine is { Source: SchoolAccessPresetSource.MachineBanjian, SchoolCode: "SCH01" },
                "a valid machine Banjian preset is selected first");
            Require(machine!.BackendUrl == "https://school.example", "the preset keeps the normalized origin");

            Write(local, """
                {"schemaVersion":1,"backendUrl":"https://local.example","schoolName":"本机学校"}
                """);
            Write(machineTools, """
                {"schemaVersion":1,"backendUrl":"https://tools.example","schoolName":"工具学校","schoolCode":null}
                """);
            machine = SchoolAccessPresetStore.ReadForStartup(paths, _ => true);
            Require(machine is { Source: SchoolAccessPresetSource.MachineBanjian, SchoolName: "示例学校" },
                "machine Banjian wins over NPEduTools and the current-user draft");

            Write(machineBanjian, """
                {"schemaVersion":1,"backendUrl":"http://insecure.example","schoolName":"无效学校"}
                """);
            machine = SchoolAccessPresetStore.ReadForStartup(paths, _ => true);
            Require(machine is { Source: SchoolAccessPresetSource.MachineNpeEduTools, SchoolName: "工具学校" },
                "an invalid higher-priority preset falls through to NPEduTools");

            machine = SchoolAccessPresetStore.ReadForStartup(paths, _ => false);
            Require(machine is { Source: SchoolAccessPresetSource.LocalDownloader, SchoolName: "本机学校" },
                "an untrusted machine preset falls through to the current-user downloader preset");

            string import = Path.Combine(root, "manual.np-school.json");
            Write(import, """
                {"schemaVersion":1,"backendUrl":"https://manual.example","schoolName":"导入学校","schoolCode":"M-01"}
                """);
            var imported = SchoolAccessPresetStore.ReadImportedFile(import);
            Require(imported is { Source: SchoolAccessPresetSource.ManualImport, SchoolCode: "M-01" },
                "manual import returns its explicit source");

            Write(import, """
                {"schemaVersion":1,"backendUrl":"https://manual.example","schoolName":"导入学校","extra":true}
                """);
            RequireThrows<InvalidDataException>(() => SchoolAccessPresetStore.ReadImportedFile(import),
                "manual import rejects unknown fields");

            Write(local, """
                {"schemaVersion":1,"backendUrl":"https://local.example/","schoolName":"本机学校","schoolName":"重复学校"}
                """);
            Require(SchoolAccessPresetStore.ReadForStartup(new(null, null, local), _ => true) is null,
                "duplicate JSON fields are rejected");

            Write(local, """{"schemaVersion":1,"backendUrl":"http://local.example/","schoolName":"本机学校"}""");
            Require(SchoolAccessPresetStore.ReadForStartup(new(null, null, local), _ => true) is null,
                "non-HTTPS presets are rejected for Banjian");

            Write(local, """{"schemaVersion":1,"backendUrl":"https://local.example/","schoolName":"本机学校","schoolCode":"BAD CODE"}""");
            Require(SchoolAccessPresetStore.ReadForStartup(new(null, null, local), _ => true) is null,
                "invalid school codes are rejected");

            File.WriteAllText(local, "{\"schemaVersion\":1,\"backendUrl\":\"https://local.example/\",\"schoolName\":\"本机学校\"}" + new string(' ', 9000));
            Require(SchoolAccessPresetStore.ReadForStartup(new(null, null, local), _ => true) is null,
                "oversized preset files are rejected");

            Write(local, """
                {"schemaVersion":1,"backendUrl":"https://link-target.example","schoolName":"链接目标学校"}
                """);
            string link = Path.Combine(root, "reparse.np-school.json");
            try
            {
                File.CreateSymbolicLink(link, local);
                Require(SchoolAccessPresetStore.ReadForStartup(new(null, null, link), _ => true) is null,
                    "a reparse-point preset is rejected before parsing");
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or
                NotSupportedException)
            {
                Console.WriteLine("SKIP reparse-point preset check (symbolic links unavailable).");
            }

            string profile = Path.Combine(root, "profile");
            var credentials = new SchoolNoticeProfile(profile);
            Require(credentials.ReadStartup().State == SavedNoticeState.Missing, "missing credentials are diagnosed without throwing");
            credentials.Save(new("https://school.example/", "SCH01", "screen-1",
                new SchoolScreenSession("token", "binding", "school", "高二 4 班")));
            var usable = credentials.ReadStartup();
            Require(usable.State == SavedNoticeState.Usable && usable.Saved?.Session?.Token == "token",
                "usable credentials are classified as usable");
            credentials.Save(new("https://school.example/", "SCH01", "screen-1", null));
            var missingSession = credentials.ReadStartup();
            Require(missingSession.State == SavedNoticeState.SessionMissing &&
                missingSession.Saved?.LoginCode == "screen-1",
                "a missing session is distinguished from a damaged profile");
            string session = Path.Combine(profile, "notice-screen.dpapi");
            File.WriteAllBytes(session, [1, 2, 3]);
            Require(credentials.ReadStartup().State == SavedNoticeState.MalformedOrUnreadable && File.Exists(session),
                "a damaged DPAPI file is reported and never deleted");

            CheckDetailedRead(root);
            CheckEnvelopeAndProvisioning(root);
            CheckInstallerContract();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void CheckDetailedRead(string root)
    {
        string machine = Path.Combine(root, "detailed-machine.json");
        string local = Path.Combine(root, "detailed-local.json");
        var paths = new SchoolAccessPresetPaths(machine, null, local);
        Write(machine, """
            {"schemaVersion":1,"backendUrl":"http://insecure.example","schoolName":"HTTP 学校"}
            """);
        Write(local, """
            {"schemaVersion":1,"backendUrl":"https://secure.example","schoolName":"HTTPS 学校"}
            """);
        var fallback = SchoolAccessPresetStore.ReadForStartupDetailed(paths, _ => true);
        Require(fallback.Issue == SchoolAccessPresetReadIssue.None &&
            fallback.Preset?.SchoolName == "HTTPS 学校",
            "an insecure higher-priority preset falls back to a valid HTTPS preset");

        File.Delete(local);
        var insecure = SchoolAccessPresetStore.ReadForStartupDetailed(paths, _ => true);
        Require(insecure is { Preset: null, Issue: SchoolAccessPresetReadIssue.InsecureScheme } &&
            insecure.IssueMessage == "检测到学校预配置，但地址不是 HTTPS，班笺无法连接；请管理员更新为 HTTPS 地址。",
            "an HTTP-only preset reports a visible InsecureScheme diagnostic");
    }

    private static void CheckEnvelopeAndProvisioning(string root)
    {
        const string httpsJson = """
            {"schemaVersion":1,"backendUrl":"https://provision.example","schoolName":"交付学校","schoolCode":"P-01"}
            """;
        const string httpJson = """
            {"schemaVersion":1,"backendUrl":"http://provision.example","schoolName":"HTTP 交付学校"}
            """;
        string httpsEnvelope = Encode(httpsJson);
        string httpEnvelope = Encode(httpJson);

        var valid = SchoolAccessPresetStore.ReadEnvelopeDetailed(httpsEnvelope);
        Require(valid.ExitCode == 0 && valid.Preset?.SchoolName == "交付学校",
            "a valid HTTPS envelope decodes successfully");
        Require(SchoolAccessPresetStore.ReadEnvelopeDetailed(httpsEnvelope + "=").ExitCode == 2,
            "padded Base64Url envelopes are rejected");
        Require(SchoolAccessPresetStore.ReadEnvelopeDetailed("not+a-valid-envelope").ExitCode == 2,
            "illegal envelope characters are rejected");
        Require(SchoolAccessPresetStore.ReadEnvelopeDetailed(new string('A', 10924)).ExitCode == 2,
            "oversized envelopes are rejected");
        Require(SchoolAccessPresetStore.ReadEnvelopeDetailed(httpEnvelope).ExitCode == 4,
            "an HTTP envelope reports the dedicated exit code 4");
        Require(SchoolAccessPresetStore.ReadEnvelopeDetailed(
            Encode("""{"schemaVersion":2,"backendUrl":"https://bad.example","schoolName":"坏学校"}""")).ExitCode == 2,
            "an invalid schema envelope is rejected");

        string deniedRoot = Path.Combine(root, "provision-denied", "Banjian", "Provisioning");
        Require(SchoolAccessPresetStore.ProvisionMachine(httpsEnvelope, deniedRoot,
            isAdministrator: () => false, machineTrust: _ => true,
            ensureProtectedDirectory: path => { Directory.CreateDirectory(path); }) == 3,
            "provisioning rejects a non-administrator before touching disk");
        Require(!Directory.Exists(deniedRoot), "a rejected non-administrator leaves no provisioning directory");

        string httpRoot = Path.Combine(root, "provision-http", "Banjian", "Provisioning");
        Require(SchoolAccessPresetStore.ProvisionMachine(httpEnvelope, httpRoot,
            isAdministrator: () => true, machineTrust: _ => true,
            ensureProtectedDirectory: path => { Directory.CreateDirectory(path); }) == 4,
            "provisioning refuses an HTTP envelope before writing");
        Require(!Directory.Exists(httpRoot), "an HTTP envelope leaves no provisioning directory");

        string machineRoot = Path.Combine(root, "provision-ok", "Banjian", "Provisioning");
        int first = SchoolAccessPresetStore.ProvisionMachine(httpsEnvelope, machineRoot,
            isAdministrator: () => true, machineTrust: _ => true,
            ensureProtectedDirectory: path => { Directory.CreateDirectory(path); });
        string target = Path.Combine(machineRoot, "school-access-v1.json");
        Require(first == 0 && File.Exists(target), "a valid controlled provisioning write succeeds");
        using (JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(target)))
        {
            JsonElement json = document.RootElement;
            Require(json.GetProperty("schemaVersion").GetInt32() == 1 &&
                json.GetProperty("backendUrl").GetString() == "https://provision.example" &&
                json.GetProperty("schoolName").GetString() == "交付学校" &&
                json.GetProperty("schoolCode").GetString() == "P-01",
                "the provisioned file contains the canonical schema-v1 fields");
        }
        Require(Directory.GetFiles(machineRoot, ".school-access-*.tmp").Length == 0,
            "successful provisioning leaves no temporary file");
        int second = SchoolAccessPresetStore.ProvisionMachine(httpsEnvelope, machineRoot,
            isAdministrator: () => true, machineTrust: _ => true,
            ensureProtectedDirectory: path => { Directory.CreateDirectory(path); });
        Require(second == 0 && Directory.GetFiles(machineRoot, ".school-access-*.tmp").Length == 0,
            "re-provisioning the same preset is idempotent");

        string reparseRoot = Path.Combine(root, "provision-reparse", "Banjian", "Provisioning");
        Directory.CreateDirectory(reparseRoot);
        string reparseTarget = Path.Combine(reparseRoot, "school-access-v1.json");
        string backing = Path.Combine(root, "reparse-backing.json");
        Write(backing, httpsJson);
        try
        {
            File.CreateSymbolicLink(reparseTarget, backing);
            Require(SchoolAccessPresetStore.ProvisionMachine(httpsEnvelope, reparseRoot,
                isAdministrator: () => true, machineTrust: _ => true,
                ensureProtectedDirectory: path => { Directory.CreateDirectory(path); }) == 3,
                "a reparse-point target is rejected");
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or NotSupportedException)
        {
            Console.WriteLine("SKIP provisioning reparse-point check (symbolic links unavailable).");
        }

        string directoryTargetRoot = Path.Combine(root, "provision-directory-target", "Banjian", "Provisioning");
        Directory.CreateDirectory(directoryTargetRoot);
        Directory.CreateDirectory(Path.Combine(directoryTargetRoot, "school-access-v1.json"));
        Require(SchoolAccessPresetStore.ProvisionMachine(httpsEnvelope, directoryTargetRoot,
            isAdministrator: () => true, machineTrust: _ => true,
            ensureProtectedDirectory: path => { Directory.CreateDirectory(path); }) == 3,
            "a directory at the target path is rejected");
    }

    private static void CheckInstallerContract()
    {
        string installer = FindRepositoryFile(Path.Combine("installer", "Banjian.iss"));
        string text = File.ReadAllText(installer);
        Require(text.Contains("SchoolAccessProvisioningVersion", StringComparison.Ordinal) &&
            text.Contains("NPSCHOOLACCESS", StringComparison.Ordinal) &&
            text.Contains("--provision-school-access", StringComparison.Ordinal),
            "the installer declares the capability marker and school-access delivery hook");
        var delivery = text[text.IndexOf("function DeliverSchoolAccess", StringComparison.Ordinal)..];
        Require(delivery.Contains("Result := Length(Preset) = 0;") &&
            delivery.Contains("Result := ResultCode = 0;") && delivery.Contains("SchoolPending := not DeliverSchoolAccess;") &&
            delivery.Contains("WizardForm.FinishedLabel.Caption := CustomMessage('SchoolPending')") &&
            delivery.Split('\n').Where(line => line.Contains("Log(")).Single().Trim() ==
                "Log('Banjian installed. School setup pending.');",
            "missing presets are optional and delivery failures have a visible, content-free setup status");
    }

    private static string FindRepositoryFile(string relative)
    {
        string? current = AppContext.BaseDirectory;
        while (current is not null)
        {
            string candidate = Path.Combine(current, relative);
            if (File.Exists(candidate)) return candidate;
            current = Directory.GetParent(current)?.FullName;
        }
        throw new InvalidOperationException($"Could not find repository file: {relative}");
    }

    private static string Encode(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void Write(string path, string content) => File.WriteAllText(path, content);

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    private static void RequireThrows<T>(Action action, string description) where T : Exception
    {
        try { action(); }
        catch (T) { Console.WriteLine("PASS " + description); return; }
        throw new InvalidOperationException(description);
    }
}
