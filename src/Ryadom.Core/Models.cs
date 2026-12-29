namespace Ryadom.Core;

public enum TransferDirection
{
    Outgoing,
    Incoming
}

public enum UpdateInstallMode
{
    Manual,
    PromptToInstall,
    Automatic
}

public enum AppLanguage
{
    English,
    Russian
}

public enum TransferStatus
{
    Waiting,
    Active,
    Completed,
    Declined,
    Canceled,
    Failed
}

public static class TransferStatusExtensions
{
    public static bool IsTerminal(this TransferStatus status) =>
        status is TransferStatus.Completed or TransferStatus.Declined or TransferStatus.Canceled or TransferStatus.Failed;
}

public sealed class TransferFile
{
    public string RelativePath { get; set; } = "";
    public long Size { get; set; }
}

public sealed class TrustedDevice
{
    public string DeviceId { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset AddedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string DeviceType { get; set; } = "desktop";
}

public sealed record PeerInfo(
    string Id,
    string Name,
    string IpAddress,
    int TcpPort,
    bool IsOnline,
    DateTimeOffset LastSeenUtc,
    string PublicKey,
    string DeviceType = "desktop",
    string AppVersion = "",
    bool ClipboardAvailable = false,
    int CastPort = 0);

public sealed class TransferHistoryEntry
{
    public string Id { get; set; } = "";
    public TransferDirection Direction { get; set; }
    public string PeerId { get; set; } = "";
    public string PeerName { get; set; } = "";
    public List<TransferFile> Files { get; set; } = new();
    public long TotalBytes { get; set; }
    public long BytesTransferred { get; set; }
    public TransferStatus Status { get; set; }
    public string? Message { get; set; }
    public string? SavedFolder { get; set; }
    public List<string> LocalFilePaths { get; set; } = new();
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed record BroadcastResult(
    IReadOnlyList<string> TransferIds,
    IReadOnlyList<string> SkippedNames);

public sealed record SendSource(string SourcePath, string RelativePath, long Size);

public sealed record TransferSnapshot(
    string Id,
    TransferDirection Direction,
    string PeerId,
    string PeerName,
    IReadOnlyList<TransferFile> Files,
    long TotalBytes,
    long BytesTransferred,
    TransferStatus Status,
    string? Message,
    string? SavedFolder,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<string>? LocalFilePaths = null);

public sealed record OfferRequest(
    string TransferId,
    string SenderId,
    string SenderName,
    string SenderIpAddress,
    IReadOnlyList<TransferFile> Files,
    long TotalBytes,
    DateTimeOffset ReceivedAtUtc);
