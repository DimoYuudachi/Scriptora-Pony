namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// ChatGPT接続用のホスト識別子を管理する
/// </summary>
public sealed class ChatGptHostIdentity
{
    private readonly string _filePath;

    public ChatGptHostIdentity()
    {
        _filePath = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "OjtAssistant",
            "chatgpt-host-id.txt");
    }

    public string GetOrCreate()
    {
        var directory = Path.GetDirectoryName(_filePath)!;

        Directory.CreateDirectory(directory);

        if (File.Exists(_filePath))
        {
            var existing = File.ReadAllText(_filePath).Trim();

            if (existing.StartsWith(
                    "urn:uuid:",
                    StringComparison.Ordinal) &&
                Guid.TryParse(existing[9..], out _))
            {
                return existing;
            }

            throw new InvalidDataException(
                "ホスト識別子が正しくありません。");
        }

        var hostId = $"urn:uuid:{Guid.NewGuid():D}";

        File.WriteAllText(_filePath, hostId);

        return hostId;
    }
}
