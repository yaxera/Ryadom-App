using System.Diagnostics;
using System.Media;
using System.Windows;

namespace Ryadom.App;

internal enum SoundCue
{
    IncomingRequest,
    Sent,
    Received
}

/// <summary>
/// Plays the three short notification cues embedded as WAV resources.
/// SoundPlayer works asynchronously, so network processing is never blocked.
/// </summary>
internal sealed class SoundService : IDisposable
{
    private readonly Dictionary<SoundCue, SoundPlayer> _players = new();
    private bool _disposed;

    public SoundService()
    {
        _players[SoundCue.IncomingRequest] = Load("request.wav");
        _players[SoundCue.Sent] = Load("sent.wav");
        _players[SoundCue.Received] = Load("received.wav");
    }

    private static SoundPlayer Load(string fileName)
    {
        var uri = new Uri($"pack://application:,,,/Assets/Sounds/{fileName}", UriKind.Absolute);
        var resource = Application.GetResourceStream(uri)
            ?? throw new FileNotFoundException($"Звуковой ресурс не найден: {fileName}");
        return new SoundPlayer(resource.Stream);
    }

    public void Play(SoundCue cue)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var player = _players[cue];
            player.Stop();
            player.Play();
        }
        catch (Exception ex)
        {
            // Sound is a nice-to-have: a missing or busy audio device must never break transfers.
            Debug.WriteLine($"Sound playback failed ({cue}): {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var player in _players.Values)
        {
            try
            {
                player.Stop();
                player.Dispose();
            }
            catch
            {
            }
        }

        _players.Clear();
    }
}
