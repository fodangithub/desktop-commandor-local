using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace DesktopCommanderLocal;

internal sealed record LocalSettings(string DataDirectory, int Port, bool Service)
{
    public const string ServiceName = "DesktopCommanderLocal";
    public string WorkspaceFile => Path.Combine(DataDirectory, "workspaces.json");
    public string PortFile => Path.Combine(DataDirectory, "port.txt");
    public HostAllowlist Hosts => new(this);
    private string TokenFile => Path.Combine(DataDirectory, "token.dpapi");
    private DataProtectionScope Scope => Service ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser;

    public static (LocalSettings Settings, string[] Command) Parse(string[] args)
    {
        bool service = false;
        string? directory = null;
        int port = 9999;
        bool explicitPort = false;
        var words = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--service": service = true; break;
                case "--data" when i + 1 < args.Length: directory = Path.GetFullPath(args[++i]); break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[++i], out port) && port is > 0 and <= 65535:
                    explicitPort = true;
                    break;
                default: words.Add(args[i]); break;
            }
        }
        if (service && directory is not null)
            throw new ArgumentException("Service mode requires the protected machine directory.");
        var special = service ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.LocalApplicationData;
        directory ??= Path.Combine(Environment.GetFolderPath(special), ServiceName);
        string portPath = Path.Combine(directory, "port.txt");
        if (!service && !explicitPort && File.Exists(portPath) &&
            (!int.TryParse(File.ReadAllText(portPath).Trim(), out port) || port is < 1 or > 65535))
            throw new InvalidDataException("Invalid port.txt. Use a number from 1 to 65535.");
        return (new(directory, port, service), words.Count == 0 ? ["serve"] : words.ToArray());
    }

    public void Initialize()
    {
        if (Service && !Directory.Exists(DataDirectory))
            throw new InvalidOperationException("Use the service installer to provision a protected data directory.");
        Directory.CreateDirectory(DataDirectory);
        if (!File.Exists(WorkspaceFile))
        {
            using var stream = new FileStream(WorkspaceFile, FileMode.CreateNew);
            stream.Write("{\n  \"workspaces\": []\n}\n"u8);
        }
        if (!File.Exists(TokenFile))
            WriteToken(overwrite: false);
    }

    public void WriteToken(bool overwrite)
    {
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        string temp = TokenFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            byte[] encrypted = ProtectedData.Protect(secret, null, Scope);
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, TokenFile, overwrite);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            File.Delete(temp);
        }
    }

    public string ReadToken()
    {
        byte[] secret = ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, Scope);
        try
        {
            if (secret.Length != 32) throw new CryptographicException("Invalid credential.");
            return WebEncoders.Base64UrlEncode(secret);
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    public bool Accepts(StringValues authorization)
    {
        if (authorization.Count != 1 || authorization[0] is not { Length: 50 } value ||
            !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return false;

        // Reload per request so rotation and removal revoke access immediately.
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(value[7..]), Encoding.ASCII.GetBytes(ReadToken()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return false;
        }
    }
}
