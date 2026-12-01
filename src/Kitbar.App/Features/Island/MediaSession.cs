// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kitbar.App.Services;
using Windows.Media.Control;

namespace Kitbar.App.Features.Island;

public sealed record MediaState(
    string Title, string Artist, string Album, string AppId, ImageSource? Art, bool Playing,
    TimeSpan Position, TimeSpan Duration, DateTime PositionAt, bool CanSeek, bool CanNext, bool CanPrevious)
{
    /// <summary>Position now, extrapolated while playing (Windows only reports it occasionally).</summary>
    public TimeSpan CurrentPosition
    {
        get
        {
            if (!Playing) return Position;
            var p = Position + (DateTime.UtcNow - PositionAt);
            return Duration > TimeSpan.Zero && p > Duration ? Duration : p;
        }
    }

    public string AppName => AppId switch
    {
        var a when a.Contains("spotify", StringComparison.OrdinalIgnoreCase) => "Spotify",
        var a when a.Contains("chrome", StringComparison.OrdinalIgnoreCase) => "Chrome",
        var a when a.Contains("msedge", StringComparison.OrdinalIgnoreCase) => "Edge",
        var a when a.Contains("firefox", StringComparison.OrdinalIgnoreCase) => "Firefox",
        var a when a.Contains("ZuneMusic", StringComparison.OrdinalIgnoreCase) => "Media Player",
        var a when a.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase) => "Apple Music",
        _ => System.IO.Path.GetFileNameWithoutExtension(AppId.Split('!')[0]),
    };
}

/// <summary>
/// What's playing anywhere in Windows (Spotify, browsers, Media Player…) through the system media controls,
/// plus play/pause/next/previous/seek. Raises <see cref="Changed"/> on the UI thread.
/// </summary>
public sealed class MediaSession : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string _artKey = "";
    private bool _disposed;
    private readonly object _gate = new();
    private int _sequence;

    public MediaState? State { get; private set; }
    public event Action? Changed;

    private MediaSession(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public static async Task<MediaSession> CreateAsync(Dispatcher dispatcher)
    {
        var m = new MediaSession(dispatcher);
        try
        {
            m._manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            m._manager.CurrentSessionChanged += m.OnManagerChanged;
            m._manager.SessionsChanged += m.OnManagerChanged;
            m.Attach();
        }
        catch (Exception ex) { Log.Error("Media controls unavailable", ex); }
        return m;
    }

    private void OnManagerChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args) => Attach();

    private void Attach()
    {
        lock (_gate) AttachLocked();
        _ = RefreshAsync();
    }

    private void AttachLocked()
    {
        if (_disposed || _manager is null) return;
        var next = _manager.GetCurrentSession() ?? _manager.GetSessions().FirstOrDefault();
        if (!ReferenceEquals(next, _session))
        {
            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnProps;
                _session.PlaybackInfoChanged -= OnPlayback;
                _session.TimelinePropertiesChanged -= OnTimeline;
            }
            _session = next;
            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnProps;
                _session.PlaybackInfoChanged += OnPlayback;
                _session.TimelinePropertiesChanged += OnTimeline;
            }
        }
    }

    private void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _ = RefreshAsync();
    private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => _ = RefreshAsync();
    private void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) => _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        int seq = Interlocked.Increment(ref _sequence);
        try
        {
            var s = _session;
            if (s is null) { Publish(seq, null, null); return; }
            var props = await s.TryGetMediaPropertiesAsync();
            var playback = s.GetPlaybackInfo();
            var timeline = s.GetTimelineProperties();
            byte[]? art = null;
            string key = props.Title + "|" + props.Artist + "|" + props.AlbumTitle;
            // Apps often send the title first and the cover a moment later: only treat the cover as known once it loaded.
            if (key != _artKey && props.Thumbnail is null) art = [];
            if (key != _artKey && props.Thumbnail is not null)
            {
                try
                {
                    using var stream = await props.Thumbnail.OpenReadAsync();
                    using var ms = new MemoryStream();
                    await stream.AsStreamForRead().CopyToAsync(ms);
                    art = ms.ToArray();
                }
                catch (Exception) { art = null; } // try again on the next update
            }
            var controls = playback.Controls;
            var state = new MediaState(
                props.Title ?? "", props.Artist ?? "", props.AlbumTitle ?? "", s.SourceAppUserModelId ?? "", State?.Art,
                playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                timeline.Position, timeline.EndTime - timeline.StartTime, timeline.LastUpdatedTime.UtcDateTime == default ? DateTime.UtcNow : timeline.LastUpdatedTime.UtcDateTime,
                controls.IsPlaybackPositionEnabled, controls.IsNextEnabled, controls.IsPreviousEnabled);
            if (string.IsNullOrWhiteSpace(state.Title)) state = null;
            Publish(seq, state, art is null ? null : (art.Length == 0 ? (key + "#none", art) : (key, art)));
        }
        catch (Exception ex) { Log.Error("Reading media info failed", ex); }
    }

    private int _published;

    private void Publish(int seq, MediaState? state, (string Key, byte[] Bytes)? art)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || seq < _published) return; // an older refresh finished after a newer one
            _published = seq;
            if (state is not null && art is { } a)
            {
                _artKey = a.Bytes.Length == 0 ? "" : a.Key; // no cover yet: keep looking on later updates
                state = state with { Art = Decode(a.Bytes) };
            }
            State = state;
            Changed?.Invoke();
        });
    }

    private static ImageSource? Decode(byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 256;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception) { return null; }
    }

    public void PlayPause() => _ = _session?.TryTogglePlayPauseAsync();
    public void Next() => _ = _session?.TrySkipNextAsync();
    public void Previous() => _ = _session?.TrySkipPreviousAsync();
    public void Seek(TimeSpan position) => _ = _session?.TryChangePlaybackPositionAsync(position.Ticks);

    public void Dispose()
    {
        _disposed = true;
        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnManagerChanged;
            _manager.SessionsChanged -= OnManagerChanged;
        }
        lock (_gate)
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnProps;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }
    }
}
