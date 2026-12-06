using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using Banjian.Core;

namespace Banjian;

internal enum SchoolAccessPresetSource
{
    MachineBanjian,
    MachineNpeEduTools,
    LocalDownloader,
    ManualImport
}

internal enum SchoolAccessPresetReadIssue
{
    None,
    InsecureScheme
}

internal sealed record SchoolAccessPresetReadResult(SchoolAccessPreset? Preset,
    SchoolAccessPresetReadIssue Issue, string? IssueMessage);

internal sealed record SchoolAccessPreset(string BackendUrl, string SchoolName, string? SchoolCode,
    SchoolAccessPresetSource Source)
{
    internal string SourceLabel => Source switch
    {
        SchoolAccessPresetSource.MachineBanjian => "设备级 · 班笺",
        SchoolAccessPresetSource.MachineNpeEduTools => "设备级 · NPEduTools",
        SchoolAccessPresetSource.LocalDownloader => "本机暂存 · NPDownloader",
        SchoolAccessPresetSource.ManualImport => "手动导入",
        _ => "学校预配置"
    };
}

internal sealed record SchoolAccessPresetPaths(string? MachineBanjian, string? MachineNpeEduTools, string? LocalDownloader)
{
    internal static SchoolAccessPresetPaths Default()
    {
        string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        const string fileName = "school-access-v1.json";
        return new(
            common.Length == 0 ? null : Path.Combine(common, "Banjian", "Provisioning", fileName),
            common.Length == 0 ? null : Path.Combine(common, "NPEduTools", "Provisioning", fileName),
            local.Length == 0 ? null : Path.Combine(local, "NPDownloader", fileName));
    }
}

internal static class SchoolAccessPresetStore
{
    internal const int MaxBytes = 8192;
    internal const int MaxEnvelopeChars = 10923;
    internal const string ProvisionArgument = "--provision-school-access";
    private const string FileName = "school-access-v1.json";
    private const string InsecureSchemeMessage =
        "检测到学校预配置，但地址不是 HTTPS，班笺无法连接；请管理员更新为 HTTPS 地址。";

    internal static SchoolAccessPreset? ReadForStartup(SchoolAccessPresetPaths? paths = null,
        Func<string, bool>? machineTrust = null) =>
        ReadForStartupDetailed(paths, machineTrust).Preset;

    internal static SchoolAccessPresetReadResult ReadForStartupDetailed(SchoolAccessPresetPaths? paths = null,
        Func<string, bool>? machineTrust = null)
    {
        paths ??= SchoolAccessPresetPaths.Default();
        SchoolAccessPresetReadIssue issue = SchoolAccessPresetReadIssue.None;
        string? issueMessage = null;

        foreach (var (path, source, machineProtected) in new[]
        {
            (paths.MachineBanjian, SchoolAccessPresetSource.MachineBanjian, true),
            (paths.MachineNpeEduTools, SchoolAccessPresetSource.MachineNpeEduTools, true),
            (paths.LocalDownloader, SchoolAccessPresetSource.LocalDownloader, false)
        })
        {
            SchoolAccessPresetReadResult result = TryReadDetailed(path, source,
                machineProtected, machineTrust);
            if (result.Preset is not null) return result;
            if (result.Issue != SchoolAccessPresetReadIssue.None && issue == SchoolAccessPresetReadIssue.None)
            {
                issue = result.Issue;
                issueMessage = result.IssueMessage;
            }
        }

        return issue == SchoolAccessPresetReadIssue.None
            ? new(null, SchoolAccessPresetReadIssue.None, null)
            : new(null, issue, issueMessage);
    }

    internal static SchoolAccessPreset ReadImportedFile(string path)
    {
        if (!path.EndsWith(".np-school.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择以 .np-school.json 结尾的学校配置文件。");
        path = Path.GetFullPath(path);
        if (!File.Exists(path) || Directory.Exists(path))
            throw new InvalidDataException("找不到学校配置文件。");
        if (!IsRegularFile(path))
            throw new InvalidDataException("学校配置文件不是常规文件，或指向了其他位置。");
        byte[] bytes = ReadBounded(path);
        return Parse(bytes, SchoolAccessPresetSource.ManualImport) ??
            throw new InvalidDataException("学校配置文件无效。请核对学校名称、校码和后端地址。");
    }

    internal static SchoolAccessPreset? Parse(byte[] bytes, SchoolAccessPresetSource source) =>
        ParseDetailed(bytes, source).Preset;

    private static SchoolAccessPresetReadResult ParseDetailed(byte[] bytes, SchoolAccessPresetSource source)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(null, SchoolAccessPresetReadIssue.None, null);

            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty field in root.EnumerateObject())
            {
                if (field.Name is not ("schemaVersion" or "backendUrl" or "schoolName" or "schoolCode") ||
                    !fields.TryAdd(field.Name, field.Value))
                    return new(null, SchoolAccessPresetReadIssue.None, null);
            }

            if (!fields.TryGetValue("schemaVersion", out JsonElement schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1)
                return new(null, SchoolAccessPresetReadIssue.None, null);

            if (!TryText(fields, "backendUrl", out string? address) ||
                !TryText(fields, "schoolName", out string? name) || address is null || name is null)
                return new(null, SchoolAccessPresetReadIssue.None, null);

            string? code = null;
            if (fields.TryGetValue("schoolCode", out JsonElement codeValue))
            {
                if (codeValue.ValueKind == JsonValueKind.Null) code = null;
                else if (codeValue.ValueKind == JsonValueKind.String) code = codeValue.GetString();
                else return new(null, SchoolAccessPresetReadIssue.None, null);
            }

            if (name.Length is < 1 or > 191 || name != name.Trim() || HasForbiddenText(name))
                return new(null, SchoolAccessPresetReadIssue.None, null);
            if (code is not null &&
                (code.Length is < 1 or > 64 || !code.All(IsSchoolCodeCharacter)))
                return new(null, SchoolAccessPresetReadIssue.None, null);

            if (SchoolNoticeClient.TryOrigin(address, out Uri origin) &&
                string.Equals(address, origin.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal))
                return new(new SchoolAccessPreset(origin.GetLeftPart(UriPartial.Authority), name, code, source),
                    SchoolAccessPresetReadIssue.None, null);

            if (IsInsecureOrigin(address))
                return new(null, SchoolAccessPresetReadIssue.InsecureScheme, InsecureSchemeMessage);

            return new(null, SchoolAccessPresetReadIssue.None, null);
        }
        catch (JsonException) { return new(null, SchoolAccessPresetReadIssue.None, null); }
        catch (ArgumentException) { return new(null, SchoolAccessPresetReadIssue.None, null); }
    }

    private static bool IsInsecureOrigin(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? origin) &&
        origin.Scheme == Uri.UriSchemeHttp && origin.UserInfo.Length == 0 &&
        origin.AbsolutePath == "/" && origin.Query.Length == 0 && origin.Fragment.Length == 0 &&
        origin.Host.Length > 0 && origin.IsWellFormedOriginalString() &&
        string.Equals(address, origin.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal);

    internal static (SchoolAccessPreset? Preset, int ExitCode) ReadEnvelopeDetailed(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length is < 1 or > MaxEnvelopeChars ||
            value.Length % 4 == 1 || value.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            return (null, 2);

        try
        {
            string padded = value.Replace('-', '+').Replace('_', '/')
                .PadRight((value.Length + 3) / 4 * 4, '=');
            byte[] decoded = Convert.FromBase64String(padded);
            if (decoded.Length is < 1 or > MaxBytes) return (null, 2);
            SchoolAccessPresetReadResult parsed = ParseDetailed(decoded, SchoolAccessPresetSource.ManualImport);
            if (parsed.Preset is not null) return (parsed.Preset, 0);
            return parsed.Issue == SchoolAccessPresetReadIssue.InsecureScheme ? (null, 4) : (null, 2);
        }
        catch (FormatException) { return (null, 2); }
    }

    internal static int ProvisionMachine(string value, string? machineRootOverride = null,
        Func<bool>? isAdministrator = null, Func<string, bool>? machineTrust = null,
        Action<string>? ensureProtectedDirectory = null)
    {
        (SchoolAccessPreset? preset, int envelopeExit) = ReadEnvelopeDetailed(value);
        if (envelopeExit != 0) return envelopeExit;
        if (preset is null) return 2;

        if (!OperatingSystem.IsWindows() ||
            !(isAdministrator?.Invoke() ?? IsCurrentUserAdministrator()))
            return 3;

        string? common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string root = machineRootOverride ??
            (common.Length == 0 ? "" : Path.Combine(common, "Banjian", "Provisioning"));
        if (string.IsNullOrWhiteSpace(root)) return 3;

        try
        {
            root = Path.GetFullPath(root);
            bool defaultSecurity = machineRootOverride is null &&
                machineTrust is null && ensureProtectedDirectory is null;
            if (defaultSecurity)
            {
                if (common.Length == 0 ||
                    !WindowsPresetTrust.IsProtectedDirectory(common, checkWrite: false))
                    return 3;
                string productRoot = Path.GetDirectoryName(root)!;
                if (!WindowsPresetTrust.EnsureProtectedDirectory(productRoot)) return 3;
                if (!WindowsPresetTrust.EnsureProtectedDirectory(root)) return 3;
            }
            else
            {
                Directory.CreateDirectory(root);
                if (ensureProtectedDirectory is not null)
                {
                    ensureProtectedDirectory(root);
                    if (!Directory.Exists(root)) return 3;
                }
            }

            if (!Directory.Exists(root)) return 3;
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return 3;
            string target = Path.Combine(root, FileName);
            if (File.Exists(target))
            {
                FileAttributes attributes = File.GetAttributes(target);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    return 3;
                if (!(machineTrust?.Invoke(target) ??
                      WindowsPresetTrust.IsProtectedMachinePath(target)))
                    return 3;
            }

            string temporary = Path.Combine(root, ".school-access-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool moved = false;
            try
            {
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    schemaVersion = 1,
                    backendUrl = preset.BackendUrl,
                    schoolName = preset.SchoolName,
                    schoolCode = preset.SchoolCode
                }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    file.Write(bytes);
                    file.Flush(flushToDisk: true);
                }

                if (defaultSecurity)
                {
                    if (!WindowsPresetTrust.TrySetOwnerToAdministrators(temporary) ||
                        !WindowsPresetTrust.IsProtectedMachinePath(temporary))
                        return 3;
                }

                File.Move(temporary, target, overwrite: true);
                moved = true;
                if (!(machineTrust?.Invoke(target) ??
                      WindowsPresetTrust.IsProtectedMachinePath(target)))
                    return 3;
                return 0;
            }
            finally
            {
                if (!moved)
                {
                    try { File.Delete(temporary); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException or NotSupportedException or Win32Exception)
        {
            return 3;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsCurrentUserAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or
            System.Security.SecurityException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static SchoolAccessPresetReadResult TryReadDetailed(string? path, SchoolAccessPresetSource source,
        bool machineProtected, Func<string, bool>? machineTrust)
    {
        if (string.IsNullOrWhiteSpace(path)) return new(null, SchoolAccessPresetReadIssue.None, null);
        try
        {
            if (!File.Exists(path) || Directory.Exists(path) || !IsRegularFile(path))
                return new(null, SchoolAccessPresetReadIssue.None, null);
            if (machineProtected && OperatingSystem.IsWindows())
            {
                bool trusted = machineTrust?.Invoke(path) ?? WindowsPresetTrust.IsProtectedMachinePath(path);
                if (!trusted) return new(null, SchoolAccessPresetReadIssue.None, null);
            }
            else if (machineProtected && !OperatingSystem.IsWindows())
            {
                return new(null, SchoolAccessPresetReadIssue.None, null);
            }

            byte[] bytes = ReadBounded(path);
            return ParseDetailed(bytes, source);
        }
        catch (Exception)
        {
            // Preset discovery is best-effort; an unreadable or malformed source must never
            // prevent Banjian from reaching its login page.
            return new(null, SchoolAccessPresetReadIssue.None, null);
        }
    }

    private static byte[] ReadBounded(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.SequentialScan);
        if (file.Length is < 1 or > MaxBytes)
            throw new InvalidDataException("学校配置文件为空或过大。");
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static bool IsRegularFile(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    }

    private static bool TryText(Dictionary<string, JsonElement> fields, string name, out string? value)
    {
        value = null;
        if (!fields.TryGetValue(name, out JsonElement element) || element.ValueKind != JsonValueKind.String) return false;
        value = element.GetString();
        return value is not null;
    }

    private static bool IsSchoolCodeCharacter(char value) =>
        char.IsAsciiLetterOrDigit(value) || value is '.' or '_' or '-' or ':';

    private static bool HasForbiddenText(string value) => value.Any(character =>
        char.IsControl(character) ||
        char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format);

    [SupportedOSPlatform("windows")]
    internal static bool IsProtectedMachinePath(string path) => WindowsPresetTrust.IsProtectedMachinePath(path);

    [SupportedOSPlatform("windows")]
    private static class WindowsPresetTrust
    {
        private const int SeFileObject = 1;
        private const uint OwnerSecurityInformation = 0x00000001;
        private const uint DaclSecurityInformation = 0x00000004;
        private const int SecurityMaxSidSize = 68;
        private const byte AccessAllowedAceType = 0;
        private const byte AccessAllowedObjectAceType = 5;
        private const byte InheritOnlyAceFlag = 0x08;
        private const uint SddlRevision1 = 1;
        private const string ProvisioningSddl =
            "O:BAD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;RX;;;BU)";

        // Write, delete, permission and ownership rights. Generic rights are included because
        // an ACL can be authored without mapping them to file-specific bits yet.
        private const uint WriteDangerousMask = 0x40000000 | 0x10000000 |
            0x00010000 | 0x00040000 | 0x00080000 |
            0x00000002 | 0x00000004 | 0x00000010 | 0x00000040 | 0x00000100;

        private const uint ControlDangerousMask = 0x10000000 |
            0x00010000 | 0x00040000 | 0x00080000;

        [StructLayout(LayoutKind.Sequential)]
        private struct AclHeader
        {
            public byte Revision;
            public byte Sbz1;
            public ushort Size;
            public ushort AceCount;
            public ushort Sbz2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AceHeader
        {
            public byte AceType;
            public byte AceFlags;
            public ushort AceSize;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern uint GetNamedSecurityInfoW(string objectName, int objectType, uint securityInfo,
            out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr securityDescriptor);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSecurityDescriptorOwner(IntPtr securityDescriptor, out IntPtr owner,
            [MarshalAs(UnmanagedType.Bool)] out bool ownerDefaulted);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSecurityDescriptorDacl(IntPtr securityDescriptor,
            [MarshalAs(UnmanagedType.Bool)] out bool daclPresent, out IntPtr dacl,
            [MarshalAs(UnmanagedType.Bool)] out bool daclDefaulted);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetAce(IntPtr acl, uint aceIndex, out IntPtr ace);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EqualSid(IntPtr sid1, IntPtr sid2);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateWellKnownSid(int wellKnownSidType, IntPtr domainSid, IntPtr sid,
            ref uint sidSize);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl,
            uint revision, out IntPtr securityDescriptor, out uint securityDescriptorSize);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern uint SetNamedSecurityInfoW(string objectName, int objectType, uint securityInfo,
            IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateDirectoryW(string path, IntPtr securityDescriptor);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        internal static bool IsProtectedMachinePath(string path)
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return false;
                if (!IsExpectedPathEntry(path, directory: false)) return false;
                if (!HasTrustedAcl(path, checkWrite: true)) return false;

                DirectoryInfo? directory = new FileInfo(path).Directory;
                for (int level = 0; level < 2 && directory is not null; level++)
                {
                    if (!IsExpectedPathEntry(directory.FullName, directory: true) ||
                        !HasTrustedAcl(directory.FullName, checkWrite: true)) return false;
                    directory = directory.Parent;
                }
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        internal static bool IsProtectedDirectory(string path, bool checkWrite)
        {
            try
            {
                if (!OperatingSystem.IsWindows() || !IsExpectedPathEntry(path, directory: true)) return false;
                return HasTrustedAcl(path, checkWrite);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        internal static bool EnsureProtectedDirectory(string path)
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return false;
                if (!Directory.Exists(path) && !CreateProtectedDirectory(path)) return false;
                return IsProtectedDirectory(path, checkWrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        internal static bool TrySetOwnerToAdministrators(string path)
        {
            try
            {
                using var administrators = new WellKnownSid(WellKnownSidType.BuiltinAdministratorsSid);
                if (!administrators.IsValid) return false;
                return SetNamedSecurityInfoW(path, SeFileObject, OwnerSecurityInformation,
                    administrators.Pointer, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or
                System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        private static bool CreateProtectedDirectory(string path)
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(ProvisioningSddl, SddlRevision1,
                out IntPtr descriptor, out _))
                return false;
            try
            {
                if (CreateDirectoryW(path, descriptor)) return true;
                return Marshal.GetLastWin32Error() == 183 && Directory.Exists(path);
            }
            finally { LocalFree(descriptor); }
        }

        private static bool IsExpectedPathEntry(string path, bool directory)
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
            return directory
                ? (attributes & FileAttributes.Directory) != 0
                : (attributes & FileAttributes.Directory) == 0;
        }

        private static bool HasTrustedAcl(string path, bool checkWrite)
        {
            uint status = GetNamedSecurityInfoW(path, SeFileObject,
                OwnerSecurityInformation | DaclSecurityInformation,
                out _, out _, out _, out _, out IntPtr descriptor);
            if (status != 0 || descriptor == IntPtr.Zero) return false;
            try
            {
                if (!GetSecurityDescriptorOwner(descriptor, out IntPtr owner, out _) || owner == IntPtr.Zero ||
                    !IsAdministratorsOrSystem(owner)) return false;

                if (!GetSecurityDescriptorDacl(descriptor, out bool present, out IntPtr dacl, out _) ||
                    !present || dacl == IntPtr.Zero) return false;

                uint dangerous = checkWrite ? WriteDangerousMask : ControlDangerousMask;
                AclHeader header = Marshal.PtrToStructure<AclHeader>(dacl);
                for (uint index = 0; index < header.AceCount; index++)
                {
                    if (!GetAce(dacl, index, out IntPtr ace) || ace == IntPtr.Zero) return false;
                    AceHeader aceHeader = Marshal.PtrToStructure<AceHeader>(ace);
                    if ((aceHeader.AceFlags & InheritOnlyAceFlag) != 0) continue;
                    if ((aceHeader.AceType is not (AccessAllowedAceType or AccessAllowedObjectAceType)) ||
                        ((uint)Marshal.ReadInt32(ace, 4) & dangerous) == 0) continue;

                    int sidOffset = aceHeader.AceType == AccessAllowedAceType
                        ? 8
                        : ObjectAceSidOffset(ace, aceHeader);
                    if (sidOffset < 0 || sidOffset + 8 > aceHeader.AceSize) return false;
                    IntPtr sid = IntPtr.Add(ace, sidOffset);
                    if (!IsAdministratorsOrSystem(sid)) return false;
                }
                return true;
            }
            finally { LocalFree(descriptor); }
        }

        private static int ObjectAceSidOffset(IntPtr ace, AceHeader header)
        {
            if (header.AceSize < 12) return -1;
            int flags = Marshal.ReadInt32(ace, 8);
            int offset = 12;
            if ((flags & 1) != 0) offset += 16;
            if ((flags & 2) != 0) offset += 16;
            return offset <= header.AceSize ? offset : -1;
        }

        private static bool IsAdministratorsOrSystem(IntPtr sid)
        {
            using var administrators = new WellKnownSid(WellKnownSidType.BuiltinAdministratorsSid);
            using var system = new WellKnownSid(WellKnownSidType.LocalSystemSid);
            return administrators.Matches(sid) || system.Matches(sid);
        }

        private sealed class WellKnownSid : IDisposable
        {
            private IntPtr _sid;

            internal WellKnownSid(WellKnownSidType type)
            {
                _sid = Marshal.AllocHGlobal(SecurityMaxSidSize);
                uint size = SecurityMaxSidSize;
                if (!CreateWellKnownSid((int)type, IntPtr.Zero, _sid, ref size))
                {
                    Marshal.FreeHGlobal(_sid);
                    _sid = IntPtr.Zero;
                }
            }

            internal bool IsValid => _sid != IntPtr.Zero;
            internal IntPtr Pointer => _sid;
            internal bool Matches(IntPtr sid) => _sid != IntPtr.Zero && sid != IntPtr.Zero && EqualSid(_sid, sid);

            public void Dispose()
            {
                if (_sid == IntPtr.Zero) return;
                Marshal.FreeHGlobal(_sid);
                _sid = IntPtr.Zero;
            }
        }
    }
}
