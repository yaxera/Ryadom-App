using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Ryadom.Core;

namespace Ryadom.App;

public sealed class PeerVm : INotifyPropertyChanged
{
    private string _name = "";
    private string _ipAddress = "";
    private string _deviceType = "desktop";
    private bool _isOnline;

    public PeerVm(string id)
    {
        Id = id;
    }

    public string Id { get; }
    public DateTimeOffset LastSeenUtc { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name
    {
        get => _name;
        private set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public string IpAddress
    {
        get => _ipAddress;
        private set
        {
            if (_ipAddress != value)
            {
                _ipAddress = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PresenceText));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public bool IsOnline
    {
        get => _isOnline;
        private set
        {
            if (_isOnline != value)
            {
                _isOnline = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PresenceText));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public string PresenceText => IsOnline ? $"в сети · {IpAddress}" : "не в сети";
    public string ToolTipText => IsOnline ? $"{Name}\n{IpAddress} · в сети" : $"{Name}\nне в сети";
    public bool IsPhone => string.Equals(_deviceType, "phone", StringComparison.OrdinalIgnoreCase);
    public string IconGlyph => IsPhone ? "\uE8EA" : "\uE7F8";

    public void Update(PeerInfo peer)
    {
        Name = peer.Name;
        IpAddress = peer.IpAddress;
        LastSeenUtc = peer.LastSeenUtc;
        IsOnline = peer.IsOnline;
        var deviceType = string.Equals(peer.DeviceType, "phone", StringComparison.OrdinalIgnoreCase)
            ? "phone"
            : "desktop";
        if (_deviceType != deviceType)
        {
            _deviceType = deviceType;
            OnPropertyChanged(nameof(IsPhone));
            OnPropertyChanged(nameof(IconGlyph));
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class StagedItemVm
{
    public StagedItemVm(StagedGroup group)
    {
        Group = group;
    }

    public StagedGroup Group { get; }
    public string Id => Group.RootPath;
    public string Name => Group.Name;
    public string IconGlyph => Group.IsFolder ? "\uE8B7" : "\uE7C3";
    public string Summary => (Group.IsFolder ? $"{Group.Files.Count} {UiText.Files(Group.Files.Count)} · " : "") + UiText.FormatSize(Group.TotalSize);
}

public sealed class PeerSettingsVm : INotifyPropertyChanged
{
    private bool _isTrusted;

    public PeerSettingsVm(
        string id,
        string name,
        bool isOnline,
        string details,
        bool isTrusted,
        string deviceType = "desktop")
    {
        Id = id;
        Name = name;
        IsOnline = isOnline;
        Details = details;
        DeviceType = deviceType;
        _isTrusted = isTrusted;
    }

    public string Id { get; }
    public string Name { get; }
    public bool IsOnline { get; }
    public string Details { get; }
    public string DeviceType { get; }
    public string IconGlyph => string.Equals(DeviceType, "phone", StringComparison.OrdinalIgnoreCase)
        ? "\uE8EA"
        : "\uE7F8";

    public bool IsTrusted
    {
        get => _isTrusted;
        set
        {
            if (_isTrusted != value)
            {
                _isTrusted = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTrusted)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class TransferFileLinkVm
{
    public TransferFileLinkVm(string displayName, string fullPath)
    {
        DisplayName = displayName;
        FullPath = fullPath;
    }

    public string DisplayName { get; }
    public string FullPath { get; }
}

public sealed class TransferVm : INotifyPropertyChanged
{
    private const int MaxVisibleFileLinks = 6;
    private TransferSnapshot _snapshot;

    public TransferVm(TransferSnapshot snapshot)
    {
        _snapshot = snapshot;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Id => _snapshot.Id;
    public TransferStatus Status => _snapshot.Status;
    public DateTimeOffset StartedAtUtc => _snapshot.StartedAtUtc;
    public DateTimeOffset UpdatedAtUtc => _snapshot.UpdatedAtUtc;
    public bool IsActive => _snapshot.Status is TransferStatus.Waiting or TransferStatus.Active;
    public bool ShowProgress => IsActive;
    public bool ShowTitle => !(FileLinks.Count == 1 && _snapshot.Files.Count == 1 && _snapshot.Status == TransferStatus.Completed);

    public IReadOnlyList<TransferFileLinkVm> FileLinks
    {
        get
        {
            if (_snapshot.Status != TransferStatus.Completed)
            {
                return Array.Empty<TransferFileLinkVm>();
            }

            var localPaths = _snapshot.LocalFilePaths ?? Array.Empty<string>();
            var links = new List<TransferFileLinkVm>();
            for (var i = 0; i < _snapshot.Files.Count && i < localPaths.Count && links.Count < MaxVisibleFileLinks; i++)
            {
                if (string.IsNullOrWhiteSpace(localPaths[i]))
                {
                    continue;
                }

                links.Add(new TransferFileLinkVm(
                    _snapshot.Files[i].RelativePath.Replace("/", " › "),
                    localPaths[i]));
            }

            return links;
        }
    }

    public bool HasFileLinks => FileLinks.Count > 0;
    public bool HasMoreFileLinks => (_snapshot.LocalFilePaths?.Count ?? 0) > FileLinks.Count;

    public string MoreFilesText
    {
        get
        {
            var count = Math.Max(0, (_snapshot.LocalFilePaths?.Count ?? 0) - FileLinks.Count);
            return count > 0 ? $"и ещё {count} {UiText.Files(count)}" : "";
        }
    }

    public string? OpenFolderPath
    {
        get
        {
            if (_snapshot.Status != TransferStatus.Completed)
            {
                return null;
            }

            if (_snapshot.Direction == TransferDirection.Incoming)
            {
                return _snapshot.SavedFolder;
            }

            var first = _snapshot.LocalFilePaths?.FirstOrDefault();
            return string.IsNullOrWhiteSpace(first) ? null : Path.GetDirectoryName(first);
        }
    }

    public bool ShowOpenFolder => HasMoreFileLinks && !string.IsNullOrWhiteSpace(OpenFolderPath);

    public bool CanCancel =>
        _snapshot.Status == TransferStatus.Active ||
        (_snapshot.Status == TransferStatus.Waiting && _snapshot.Direction == TransferDirection.Outgoing);

    public double ProgressPercent
    {
        get
        {
            if (_snapshot.TotalBytes <= 0)
            {
                return _snapshot.Status == TransferStatus.Completed ? 100 : 0;
            }

            return Math.Round(Math.Clamp((double)_snapshot.BytesTransferred / _snapshot.TotalBytes * 100, 0, 100), 1);
        }
    }

    public string Title
    {
        get
        {
            if (_snapshot.Files.Count == 1)
            {
                return Path.GetFileName(_snapshot.Files[0].RelativePath);
            }

            return $"{_snapshot.Files.Count} {UiText.Files(_snapshot.Files.Count)}";
        }
    }

    public string Subtitle =>
        $"{(_snapshot.Direction == TransferDirection.Outgoing ? "Для" : "От")} {_snapshot.PeerName} · {UiText.FormatSize(_snapshot.TotalBytes)}";

    public string StatusText
    {
        get
        {
            var percent = Math.Floor(ProgressPercent);
            switch (_snapshot.Status)
            {
                case TransferStatus.Waiting:
                    return _snapshot.Direction == TransferDirection.Outgoing
                        ? "Ожидает подтверждения…"
                        : "Ожидает вашего ответа";
                case TransferStatus.Active:
                    if (ProgressPercent >= 99.9)
                    {
                        return "Завершаем…";
                    }

                    return $"{(_snapshot.Direction == TransferDirection.Outgoing ? "Отправка" : "Приём")}… {percent:0}%";
                case TransferStatus.Completed:
                    var time = UiText.ShortTime(_snapshot.UpdatedAtUtc);
                    return _snapshot.Direction == TransferDirection.Outgoing
                        ? $"Доставлено · {time}"
                        : $"Сохранено в «{UiText.FolderName(_snapshot.SavedFolder)}» · {time}";
                case TransferStatus.Declined:
                    return _snapshot.Message ?? "Отклонено";
                case TransferStatus.Canceled:
                    return _snapshot.Message ?? "Отменено";
                case TransferStatus.Failed:
                    return _snapshot.Message ?? "Ошибка передачи";
                default:
                    return "";
            }
        }
    }

    public Brush StatusBrush => _snapshot.Status switch
    {
        TransferStatus.Completed => UiPalette.Success,
        TransferStatus.Failed => UiPalette.Danger,
        TransferStatus.Waiting => UiPalette.Warm,
        TransferStatus.Active => UiPalette.Accent,
        _ => UiPalette.Muted
    };

    public Brush IconBackground => _snapshot.Status switch
    {
        TransferStatus.Completed => UiPalette.AccentSoft,
        TransferStatus.Failed => UiPalette.DangerSoft,
        TransferStatus.Waiting => UiPalette.WarmSoft,
        TransferStatus.Active => UiPalette.AccentSoft,
        _ => UiPalette.NeutralSoft
    };

    public Brush IconForeground => _snapshot.Status switch
    {
        TransferStatus.Completed => UiPalette.Success,
        TransferStatus.Failed => UiPalette.Danger,
        TransferStatus.Waiting => UiPalette.Warm,
        TransferStatus.Active => UiPalette.Accent,
        _ => UiPalette.Muted
    };

    public string IconGlyph
    {
        get
        {
            if (_snapshot.Status == TransferStatus.Completed)
            {
                return "\uE73E";
            }

            if (_snapshot.Status == TransferStatus.Failed)
            {
                return "\uE7BA";
            }

            if (_snapshot.Status is TransferStatus.Declined or TransferStatus.Canceled)
            {
                return "\uE711";
            }

            return _snapshot.Direction == TransferDirection.Outgoing ? "\uE898" : "\uE896";
        }
    }

    public void Update(TransferSnapshot snapshot)
    {
        _snapshot = snapshot;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
