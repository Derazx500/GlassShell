using GlassShell.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace GlassShell.Modules.DynamicIsland;

/// <param name="Art">Premultiplied BGRA8, ArtSize×ArtSize, or null when the player gives no thumbnail.</param>
internal sealed record MediaInfo(string Title, string Artist, byte[]? Art, bool IsPlaying);

/// <summary>
/// Windows' global media session (GlobalSystemMediaTransportControls, "SMTC"): whatever app shows in the volume flyout.
/// Purely event-driven. <see cref="Changed"/> always fires on the UI thread.
/// </summary>
internal sealed class MediaSession(int artSize)
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private int _version; // newer refreshes win over slower in-flight ones

    public event Action<MediaInfo?>? Changed;

    public async Task StartAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.CurrentSessionChanged += (_, _) => UiThread.Post(Attach);
        Attach();
    }

    public void TogglePlayPause() => _ = _session?.TryTogglePlayPauseAsync();
    public void Next() => _ = _session?.TrySkipNextAsync();
    public void Previous() => _ = _session?.TrySkipPreviousAsync();

    private void Attach()
    {
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnSessionChanged;
            _session.PlaybackInfoChanged -= OnSessionChanged;
        }
        _session = _manager!.GetCurrentSession();
        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnSessionChanged;
            _session.PlaybackInfoChanged += OnSessionChanged;
        }
        Refresh();
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args) => UiThread.Post(Refresh);

    private async void Refresh()
    {
        int version = ++_version;
        var session = _session;
        MediaInfo? info = null;
        try
        {
            if (session != null)
            {
                var props = await session.TryGetMediaPropertiesAsync();
                bool playing = session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                byte[]? art = props.Thumbnail != null ? await DecodeSquareAsync(props.Thumbnail, artSize) : null;
                if (!string.IsNullOrEmpty(props.Title) || playing)
                    info = new MediaInfo(props.Title ?? "", props.Artist ?? "", art, playing);
            }
        }
        catch (Exception) { /* player closed mid-read or sent a broken thumbnail: show what we have (nothing) */ }
        if (version == _version) Changed?.Invoke(info);
    }

    /// <summary>Center-crops and scales the thumbnail to size×size premultiplied BGRA8.</summary>
    private static async Task<byte[]?> DecodeSquareAsync(IRandomAccessStreamReference thumbnail, int size)
    {
        try
        {
            using var stream = await thumbnail.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            double scale = (double)size / Math.Min(decoder.PixelWidth, decoder.PixelHeight);
            uint w = (uint)Math.Ceiling(decoder.PixelWidth * scale), h = (uint)Math.Ceiling(decoder.PixelHeight * scale);
            var transform = new BitmapTransform
            {
                ScaledWidth = w,
                ScaledHeight = h,
                InterpolationMode = BitmapInterpolationMode.Fant,
                Bounds = new BitmapBounds { X = (w - (uint)size) / 2, Y = (h - (uint)size) / 2, Width = (uint)size, Height = (uint)size },
            };
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            return pixels.DetachPixelData();
        }
        catch (Exception) { return null; } // some players publish thumbnails that are not decodable images
    }
}
