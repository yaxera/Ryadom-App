using System.Threading.Channels;
using Android.Content;
using Android.Media;
using Ryadom.Core;

namespace Ryadom.Tv;

/// <summary>
/// Plays raw PCM16 audio received alongside screen frames. Network reads enqueue chunks into
/// a bounded queue; a separate thread drains it into AudioTrack so slow audio never stalls video.
/// </summary>
internal sealed class TvAudioPlayer : IDisposable
{
    private readonly AudioTrack _track;
    private readonly Channel<byte[]> _queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropOldest,
        AllowSynchronousContinuations = false
    });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private readonly int _channels;
    private int _disposed;

    public TvAudioPlayer(Context context, CastAudioFormat format)
    {
        if (!format.IsPcm16)
        {
            throw new NotSupportedException("Телевизор поддерживает только PCM16-звук.");
        }

        _channels = format.Channels;
        var channelMask = format.Channels == 2 ? ChannelOut.Stereo : ChannelOut.Mono;
        var audioFormat = new AudioFormat.Builder()
            .SetEncoding(Encoding.Pcm16bit)!
            .SetSampleRate(format.SampleRate)!
            .SetChannelMask(channelMask)!
            .Build();
        var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Media)!
            .SetContentType(AudioContentType.Movie)!
            .Build();
        var minBuffer = AudioTrack.GetMinBufferSize(format.SampleRate, channelMask, Encoding.Pcm16bit);
        if (minBuffer <= 0)
        {
            minBuffer = format.SampleRate * format.Channels * 2 / 10;
        }

        var bufferSize = Math.Max(
            minBuffer * 2,
            format.SampleRate * format.Channels * 2 / 4);
        var track = new AudioTrack.Builder()
            .SetContext(context)!
            .SetAudioAttributes(attributes)!
            .SetAudioFormat(audioFormat)!
            .SetBufferSizeInBytes(bufferSize)!
            .SetTransferMode(AudioTrackMode.Stream)!
            .Build();
        if (track is null || track.State != AudioTrackState.Initialized)
        {
            try { track?.Release(); } catch { }
            throw new InvalidOperationException("Не удалось открыть аудиовыход телевизора.");
        }

        _track = track;
        try
        {
            _track.Play();
            _worker = Task.Run(PlaybackLoopAsync);
        }
        catch
        {
            try { _track.Release(); } catch { }
            throw;
        }
    }

    public void Enqueue(ReadOnlySpan<byte> pcm)
    {
        if (Volatile.Read(ref _disposed) != 0 || pcm.Length < 2)
        {
            return;
        }

        var length = pcm.Length & ~1;
        var packet = new byte[length];
        pcm[..length].CopyTo(packet);
        _queue.Writer.TryWrite(packet);
    }

    private async Task PlaybackLoopAsync()
    {
        try
        {
            await foreach (var packet in _queue.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                var offset = 0;
                while (offset < packet.Length && !_cts.IsCancellationRequested)
                {
                    var written = _track.Write(packet, offset, packet.Length - offset);
                    if (written <= 0)
                    {
                        return;
                    }

                    offset += written;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Java.Lang.Throwable)
        {
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.Writer.TryComplete();
        try { _cts.Cancel(); } catch { }
        try { _track.Pause(); } catch { }
        try { _track.Flush(); } catch { }
        try { _track.Stop(); } catch { }
        try { _track.Release(); } catch { }
        try { _worker.Wait(TimeSpan.FromSeconds(1)); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
