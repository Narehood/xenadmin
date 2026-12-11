using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using XcpNgCenter.Rfb;

namespace XcpNgCenter.Shell.Services;

/// <summary>
/// Read-only Avalonia framebuffer backed by a BGRA32 pixel store and <see cref="WriteableBitmap"/>.
/// RFB helper-thread callbacks update the store; UI-thread sync refreshes the bitmap.
/// </summary>
public sealed class AvaloniaRfbFramebuffer : IRfbFramebuffer, IDisposable
{
    private readonly object _gate = new();
    private byte[] _pixels = Array.Empty<byte>();
    private int _width;
    private int _height;
    private bool _disposed;
    private bool _uiUpdateQueued;
    private bool _uiUpdatePending;
    private bool _desktopResizedPending;
    private bool _cursorUpdateQueued;
    private WriteableBitmap? _bitmap;
    private WriteableBitmap? _bitmapAlt;
    private WriteableBitmap? _cursorBitmap;
    private int _cursorHotspotX;
    private int _cursorHotspotY;
    private byte[]? _pendingCursorBgra;
    private int _pendingCursorStride;
    private int _pendingCursorWidth;
    private int _pendingCursorHeight;
    private int _pendingCursorHotX;
    private int _pendingCursorHotY;

    public AvaloniaRfbFramebuffer(string vmName, string uuid)
    {
        VmName = vmName;
        Uuid = uuid;
    }

    public string VmName { get; }
    public string Uuid { get; }

    public WriteableBitmap? Bitmap
    {
        get
        {
            lock (_gate)
                return _bitmap;
        }
    }

    public int DesktopWidth
    {
        get
        {
            lock (_gate)
                return _width;
        }
    }

    public int DesktopHeight
    {
        get
        {
            lock (_gate)
                return _height;
        }
    }

    public WriteableBitmap? CursorBitmap
    {
        get
        {
            lock (_gate)
                return _cursorBitmap;
        }
    }

    public PixelPoint CursorHotspot
    {
        get
        {
            lock (_gate)
                return new PixelPoint(_cursorHotspotX, _cursorHotspotY);
        }
    }

    public event Action? FramePresented;
    public event Action<int, int>? DesktopResized;
    public event Action? CursorChanged;

    public void Bell()
    {
        // Preview: no audio.
    }

    public void CutText(string text)
    {
        // Guest clipboard sync is deferred.
    }

    public void SetCursor(byte[] bgra, int offset, int stride, int hotspotX, int hotspotY, int width, int height)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            if (width <= 0 || height <= 0 || bgra.Length == 0)
            {
                _pendingCursorBgra = null;
                _pendingCursorWidth = 0;
                _pendingCursorHeight = 0;
            }
            else
            {
                var copy = new byte[height * width * 4];
                for (var row = 0; row < height; row++)
                {
                    Buffer.BlockCopy(
                        bgra,
                        offset + row * stride,
                        copy,
                        row * width * 4,
                        width * 4);
                }

                _pendingCursorBgra = copy;
                _pendingCursorStride = width * 4;
                _pendingCursorWidth = width;
                _pendingCursorHeight = height;
                _pendingCursorHotX = Math.Clamp(hotspotX, 0, Math.Max(0, width - 1));
                _pendingCursorHotY = Math.Clamp(hotspotY, 0, Math.Max(0, height - 1));
            }

            if (_cursorUpdateQueued)
                return;
            _cursorUpdateQueued = true;
        }

        Dispatcher.UIThread.Post(ApplyPendingCursor);
    }

    private void ApplyPendingCursor()
    {
        WriteableBitmap? old = null;
        lock (_gate)
        {
            _cursorUpdateQueued = false;
            if (_disposed)
                return;

            old = _cursorBitmap;
            _cursorBitmap = null;

            if (_pendingCursorBgra != null && _pendingCursorWidth > 0 && _pendingCursorHeight > 0)
            {
                // Cursor BGRA from RFB is straight (unpremultiplied) alpha.
                var bmp = new WriteableBitmap(
                    new PixelSize(_pendingCursorWidth, _pendingCursorHeight),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Unpremul);

                using (var fb = bmp.Lock())
                {
                    var srcStride = _pendingCursorStride;
                    var dstStride = fb.RowBytes;
                    for (var row = 0; row < _pendingCursorHeight; row++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(
                            _pendingCursorBgra,
                            row * srcStride,
                            IntPtr.Add(fb.Address, row * dstStride),
                            Math.Min(srcStride, dstStride));
                    }
                }

                _cursorBitmap = bmp;
                _cursorHotspotX = _pendingCursorHotX;
                _cursorHotspotY = _pendingCursorHotY;
            }
            else
            {
                _cursorHotspotX = 0;
                _cursorHotspotY = 0;
            }
        }

        try { old?.Dispose(); } catch { /* ignore */ }
        CursorChanged?.Invoke();
    }

    public void DesktopSize(int width, int height)
    {
        if (width <= 0)
            width = 1;
        if (height <= 0)
            height = 1;

        lock (_gate)
        {
            if (_disposed)
                return;

            if (_width == width && _height == height)
                return;

            // Keep a modest amount of headroom during repeated guest mode changes.
            // Clear every visible byte so an incomplete update cannot show old pixels.
            var bytes = checked(width * height * 4);
            if (_pixels.Length < bytes || _pixels.Length / 2 > bytes)
                _pixels = new byte[bytes];
            else
                _pixels.AsSpan(0, bytes).Clear();
            _width = width;
            _height = height;
            // Keep ownership until the UI flush replaces/disposes each old buffer.
            // Nulling them here loses the native resources on every desktop resize.
        }

        QueueUiSync(resized: true);
    }

    public void DrawImage(byte[] bgra, int offset, int stride, int x, int y, int width, int height)
    {
        lock (_gate)
        {
            if (_disposed || _width <= 0 || _height <= 0 || width <= 0 || height <= 0)
                return;

            var dstStride = _width * 4;
            for (var row = 0; row < height; row++)
            {
                var dy = y + row;
                if (dy < 0 || dy >= _height)
                    continue;

                var copyWidth = width;
                var srcCol = 0;
                var dstCol = x;
                if (dstCol < 0)
                {
                    srcCol = -dstCol;
                    copyWidth += dstCol;
                    dstCol = 0;
                }

                if (dstCol + copyWidth > _width)
                    copyWidth = _width - dstCol;
                if (copyWidth <= 0)
                    continue;

                Buffer.BlockCopy(
                    bgra,
                    offset + row * stride + srcCol * 4,
                    _pixels,
                    dy * dstStride + dstCol * 4,
                    copyWidth * 4);
            }
        }
    }

    public void FillRectangle(int x, int y, int width, int height, RfbColor color)
    {
        lock (_gate)
        {
            if (_disposed || _width <= 0 || _height <= 0 || width <= 0 || height <= 0)
                return;

            var b = color.B;
            var g = color.G;
            var r = color.R;
            var dstStride = _width * 4;

            for (var row = 0; row < height; row++)
            {
                var dy = y + row;
                if (dy < 0 || dy >= _height)
                    continue;

                for (var col = 0; col < width; col++)
                {
                    var dx = x + col;
                    if (dx < 0 || dx >= _width)
                        continue;
                    var i = dy * dstStride + dx * 4;
                    _pixels[i] = b;
                    _pixels[i + 1] = g;
                    _pixels[i + 2] = r;
                    _pixels[i + 3] = 0xFF;
                }
            }
        }
    }

    public void CopyRectangle(int x, int y, int width, int height, int dx, int dy)
    {
        lock (_gate)
        {
            if (_disposed || _width <= 0 || _height <= 0 || width <= 0 || height <= 0)
                return;

            var left = (int)Math.Max(0L, dx);
            var right = (int)Math.Min(_width, (long)dx + width);
            var top = (int)Math.Max(0L, dy);
            var bottom = (int)Math.Min(_height, (long)dy + height);
            if (left >= right || top >= bottom)
                return;

            var rowBytes = (right - left) * 4;
            var stride = _width * 4;
            var sourceLeft = (long)x + left - dx;
            var validStart = (int)Math.Clamp(-sourceLeft, 0, right - left);
            var validEnd = (int)Math.Clamp(_width - sourceLeft, 0, right - left);
            // Choose a vertical direction before touching the source. Span.CopyTo
            // handles horizontal overlap within a row without a temporary frame.
            var backwards = dy > y;
            var row = backwards ? bottom - 1 : top;
            var stop = backwards ? top - 1 : bottom;
            for (; row != stop; row += backwards ? -1 : 1)
            {
                var sourceRow = (long)y + row - dy;
                var destination = _pixels.AsSpan(row * stride + left * 4, rowBytes);
                if (sourceRow < 0 || sourceRow >= _height || validStart >= validEnd)
                {
                    destination.Clear();
                    continue;
                }
                _pixels.AsSpan((int)sourceRow * stride + (int)(sourceLeft + validStart) * 4,
                    (validEnd - validStart) * 4).CopyTo(destination.Slice(validStart * 4));
                // Preserve the old snapshot behavior: offscreen source pixels
                // become zeroes, while offscreen destination pixels are ignored.
                // Clear after copying so a clipped overlapping source survives.
                destination[..(validStart * 4)].Clear();
                destination[(validEnd * 4)..].Clear();
            }
        }
    }

    public void FrameBufferUpdate() => QueueUiSync(resized: false);

    private void QueueUiSync(bool resized)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _uiUpdatePending = true;
            if (resized)
                _desktopResizedPending = true;
            // Always post on resize so DesktopResized fires even if a flush is already queued.
            if (_uiUpdateQueued && !resized)
                return;
            _uiUpdateQueued = true;
        }

        Dispatcher.UIThread.Post(FlushUiSync);
    }

    private void FlushUiSync()
    {
        using var measurement = ShellPerformanceDiagnostics.Measure("console.bitmap-flush");
        int width;
        int height;
        bool fireResized;

        lock (_gate)
        {
            _uiUpdateQueued = false;
            _uiUpdatePending = false;
            fireResized = _desktopResizedPending;
            _desktopResizedPending = false;
            if (_disposed || _width <= 0 || _height <= 0)
                return;

            width = _width;
            height = _height;
            // Avalonia 11.2.4+ often keeps a stale GPU texture for an in-place WriteableBitmap
            // mutation. Write into the back buffer, then swap so Bitmap identity changes each
            // frame and bound controls pick up keyboard echo / text cursor without a tab switch.
            EnsureBitmapSize(ref _bitmapAlt, width, height);
            using (var fb = _bitmapAlt!.Lock())
            {
                var dstStride = fb.RowBytes;
                var srcStride = width * 4;
                for (var row = 0; row < height; row++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(
                        _pixels,
                        row * srcStride,
                        IntPtr.Add(fb.Address, row * dstStride),
                        srcStride);
                }
            }

            (_bitmap, _bitmapAlt) = (_bitmapAlt, _bitmap);
        }

        if (fireResized)
            DesktopResized?.Invoke(width, height);
        FramePresented?.Invoke();
        ShellPerformanceDiagnostics.Log.ConsoleFrame(width, height);

        // If RFB wrote more pixels while we were flushing, schedule another present so the
        // last keystroke/cursor blink is not stuck until the user switches tabs.
        lock (_gate)
        {
            if (_disposed || !_uiUpdatePending || _uiUpdateQueued)
                return;
            _uiUpdateQueued = true;
        }

        Dispatcher.UIThread.Post(FlushUiSync);
    }

    private static void EnsureBitmapSize(ref WriteableBitmap? bitmap, int width, int height)
    {
        if (bitmap != null
            && bitmap.PixelSize.Width == width
            && bitmap.PixelSize.Height == height)
        {
            return;
        }

        try { bitmap?.Dispose(); } catch { /* ignore */ }
        bitmap = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
    }

    public void Dispose()
    {
        WriteableBitmap? frame;
        WriteableBitmap? frameAlt;
        WriteableBitmap? cursor;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            frame = _bitmap;
            frameAlt = _bitmapAlt;
            cursor = _cursorBitmap;
            _bitmap = null;
            _bitmapAlt = null;
            _cursorBitmap = null;
            _pendingCursorBgra = null;
            _pixels = Array.Empty<byte>();
        }

        try { frame?.Dispose(); } catch { /* ignore */ }
        try { frameAlt?.Dispose(); } catch { /* ignore */ }
        try { cursor?.Dispose(); } catch { /* ignore */ }
    }
}
