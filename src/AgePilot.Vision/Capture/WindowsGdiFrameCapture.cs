using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AgePilot.Vision.Capture;

/// <summary>
/// 以 GDI <c>PrintWindow</c> 擷取遊戲視窗。
///
/// 每幀都新建 <c>CreateCompatibleDC</c>／<c>CreateCompatibleBitmap</c> 會讓 GDI 物件
/// 持續建立與釋放，在長時間監測下造成不必要的 handle 壓力；因此同一個擷取實例會快取
/// 記憶體 DC 與點陣圖，尺寸未變時直接重用，尺寸改變或 <see cref="Dispose"/> 時才釋放。
///
/// 像素仍然每次配置新的 <c>byte[]</c>：背景的 VLM 編碼與前景主迴圈可能同時讀取畫面，
/// 共用同一個緩衝區會造成畫面撕裂。重用只限於 GDI 物件，不限於像素緩衝區。
/// </summary>
public sealed class WindowsGdiFrameCapture : IFrameCapture, IDisposable
{
    private const uint DibRgbColors = 0;
    private const uint PrintWindowRenderFullContent = 0x00000002;

    private readonly object _gate = new();
    private nint _memoryDc;
    private nint _bitmap;
    private nint _previousObject;
    private int _cachedWidth;
    private int _cachedHeight;
    private bool _disposed;

    public ValueTask<CapturedFrame> CaptureAsync(
        GameWindow window,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("GDI frame capture requires Windows.");
        }

        if (!GetWindowRect(window.Handle, out var bounds))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to read the game window bounds.");
        }

        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException($"Game window has invalid bounds: {width}x{height}.");
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var screenDc = GetDC(nint.Zero);
            if (screenDc == nint.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to acquire a reference device context.");
            }

            try
            {
                EnsureBitmap(screenDc, width, height);

                if (!PrintWindow(window.Handle, _memoryDc, PrintWindowRenderFullContent))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to render the game window into the capture bitmap.");
                }

                var info = new BitmapInfo
                {
                    Header = new BitmapInfoHeader
                    {
                        Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                        Width = width,
                        Height = -height,
                        Planes = 1,
                        BitCount = 32,
                        Compression = 0,
                    },
                };

                var pixels = new byte[checked(width * height * 4)];
                var scanLines = GetDIBits(
                    _memoryDc,
                    _bitmap,
                    0,
                    (uint)height,
                    pixels,
                    ref info,
                    DibRgbColors);

                if (scanLines != height)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to copy capture pixels.");
                }

                return ValueTask.FromResult(
                    new CapturedFrame(width, height, pixels, DateTimeOffset.UtcNow));
            }
            finally
            {
                _ = ReleaseDC(nint.Zero, screenDc);
            }
        }
    }

    /// <summary>尺寸未變時重用既有 DC／Bitmap；尺寸改變才重建並釋放舊的 GDI 物件。</summary>
    private void EnsureBitmap(nint screenDc, int width, int height)
    {
        if (_memoryDc != nint.Zero && _bitmap != nint.Zero && _cachedWidth == width && _cachedHeight == height)
            return;

        ReleaseBitmap();

        _memoryDc = CreateCompatibleDC(screenDc);
        _bitmap = CreateCompatibleBitmap(screenDc, width, height);
        if (_memoryDc == nint.Zero || _bitmap == nint.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            ReleaseBitmap();
            throw new Win32Exception(error, "Unable to allocate capture resources.");
        }

        _previousObject = SelectObject(_memoryDc, _bitmap);
        if (_previousObject == nint.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            ReleaseBitmap();
            throw new Win32Exception(error, "Unable to select the capture bitmap.");
        }

        _cachedWidth = width;
        _cachedHeight = height;
    }

    private void ReleaseBitmap()
    {
        if (_previousObject != nint.Zero && _memoryDc != nint.Zero)
        {
            _ = SelectObject(_memoryDc, _previousObject);
            _previousObject = nint.Zero;
        }

        if (_bitmap != nint.Zero)
        {
            _ = DeleteObject(_bitmap);
            _bitmap = nint.Zero;
        }

        if (_memoryDc != nint.Zero)
        {
            _ = DeleteDC(_memoryDc);
            _memoryDc = nint.Zero;
        }

        _cachedWidth = 0;
        _cachedHeight = 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseBitmap();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect bounds);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleBitmap(nint deviceContext, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint deviceContext, nint graphicObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint graphicObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint deviceContext);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(nint window, nint deviceContext, uint flags);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetDIBits(
        nint deviceContext,
        nint bitmap,
        uint startScan,
        uint scanLines,
        [Out] byte[] bits,
        ref BitmapInfo info,
        uint usage);
}
