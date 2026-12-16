using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using ModelContextProtocol;

namespace DesktopCommanderLocal;

internal static class WorkspacePaths
{
    private static readonly Regex DeviceName = new(
        @"\A(?:con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]|conin\$|conout\$) *(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string ValidateRoot(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || !Regex.IsMatch(input, @"\A[A-Za-z]:[\\/]"))
            throw new InvalidDataException("Use an absolute local drive path.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (full.Length <= 3 || new DriveInfo(full[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException("Choose a project folder on a local fixed disk.");
        CheckDirectory(full);
        return full;
    }

    public static void CheckDirectory(string full)
    {
        string path = full[..3];
        foreach (string part in full[3..].Split('\\'))
        {
            CheckPart(part);
            path = Path.Combine(path, part);
            if (!ExistsWithoutLink(path) || !Directory.Exists(path))
                throw new McpException("Workspace directory is unavailable.");
        }
    }

    public static string Resolve(Workspace workspace, string path, bool allowRoot = false)
    {
        if (allowRoot && path is "" or ".") return workspace.Root;
        if (string.IsNullOrWhiteSpace(path) || path.Length > 2048 || Path.IsPathRooted(path))
            throw new McpException("Provide a relative path within the workspace.");

        string current = workspace.Root;
        string[] parts = path.Split(['\\', '/']);
        for (int i = 0; i < parts.Length; i++)
        {
            CheckPart(parts[i]);
            current = Path.Combine(current, parts[i]);
            bool exists = ExistsWithoutLink(current);
            if (i < parts.Length - 1 && (!exists || !Directory.Exists(current)))
                throw new McpException("Parent directory does not exist.");
        }
        return current;
    }

    private static void CheckPart(string part)
    {
        if (string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part.EndsWith(' ') ||
            part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || DeviceName.IsMatch(part) ||
            part.Equals(".git", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(part, @"~[0-9]"))
            throw new McpException("Invalid or reserved path component.");
    }

    private static bool ExistsWithoutLink(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new McpException("Links and junctions are not allowed.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    // Check the actual open file before reading or modifying it. A lexical prefix
    // check alone cannot detect NTFS hard links or redirected parent directories.
    public static void VerifyHandle(FileStream file)
    {
        var handle = file.SafeFileHandle;
        var path = new StringBuilder(32768);
        uint size = GetFinalPathNameByHandleW(handle, path, (uint)path.Capacity, 0);
        if (size == 0 || size >= path.Capacity ||
            !path.ToString().Equals(@"\\?\" + file.Name, StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandle(handle, out var info) || info.NumberOfLinks != 1)
            throw new McpException("File is linked or could not be verified.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoByHandle
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoByHandle info);
}
