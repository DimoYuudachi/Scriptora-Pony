using System.Security.Cryptography;
using System.Text;

namespace OjtAssistant.Core.Models.Memory;

public static class MemoryDocumentIdentity
{
    public static string FromPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) fullPath = fullPath.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath)));
    }
}
