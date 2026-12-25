using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MajsoulReview.Models;

namespace MajsoulReview.Services;

public sealed record WindowCapture(BitmapSource Image, IntPtr WindowHandle, string WindowTitle);
public sealed record CaptureTarget(IntPtr Handle, uint ProcessId, string Title);

public static class ScreenCaptureService
{
    private const int DwmExtendedFrameBounds = 9;
    private const int VirtualScreenX = 76, VirtualScreenY = 77, VirtualScreenWidth = 78, VirtualScreenHeight = 79;
    private const int SourceCopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;

    public static WindowCapture CaptureForegroundWindow()
    {
        var target = GetForegroundTarget();
        var image = TryCapture(target) ??
            throw new InvalidOperationException("复盘窗口已变化或无法截图，请切回原窗口重试。");
        return new WindowCapture(image, target.Handle, target.Title);
    }

    public static CaptureTarget GetForegroundTarget()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var processId) == 0)
        {
            throw new InvalidOperationException("无法取得当前前台窗口。");
        }

        if (processId == Environment.ProcessId)
        {
            throw new InvalidOperationException("请先切换到雀魂复盘窗口，再按截图快捷键。");
        }

        var title = GetWindowTitle(window) ??
            throw new InvalidOperationException("无法确认窗口标题，请切回复盘窗口重试。");
        var target = new CaptureTarget(window, processId, title);
        if (!IsCurrent(target) || !TryGetCaptureBounds(window, out _))
        {
            throw new InvalidOperationException("请将复盘窗口完整显示在屏幕内，再按截图快捷键。");
        }

        return target;
    }

    public static bool IsCurrent(CaptureTarget target) =>
        target.Handle != IntPtr.Zero && target.ProcessId != Environment.ProcessId &&
        GetForegroundWindow() == target.Handle &&
        GetWindowThreadProcessId(target.Handle, out var pid) != 0 && pid == target.ProcessId &&
        IsWindowVisible(target.Handle) && !IsIconic(target.Handle) &&
        string.Equals(GetWindowTitle(target.Handle), target.Title, StringComparison.Ordinal);

    public static BitmapSource? TryCapture(CaptureTarget target)
    {
        if (!TryGetCaptureBounds(target.Handle, out var before) || !IsCurrent(target))
        {
            return null;
        }

        BitmapSource image;
        try
        {
            image = CaptureScreenRegion(before.Left, before.Top, before.Width, before.Height);
        }
        catch (InvalidOperationException) when (!IsCurrent(target))
        {
            return null;
        }

        // BitBlt reads desktop pixels. Discard frames taken across a focus, title or layout change.
        return IsCurrent(target) && TryGetWindowBounds(target.Handle, out var after) && before.Equals(after)
            ? image : null;
    }

    public static BitmapSource Crop(BitmapSource source, NormalizedCrop crop)
    {
        var x = Math.Clamp((int)Math.Round(crop.X * source.PixelWidth), 0, source.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Round(crop.Y * source.PixelHeight), 0, source.PixelHeight - 1);
        var width = Math.Clamp(
            (int)Math.Round(crop.Width * source.PixelWidth),
            1,
            source.PixelWidth - x);
        var height = Math.Clamp(
            (int)Math.Round(crop.Height * source.PixelHeight),
            1,
            source.PixelHeight - y);

        var result = new CroppedBitmap(source, new Int32Rect(x, y, width, height));
        result.Freeze();
        return result;
    }

    private static JpegBitmapEncoder CreateJpegEncoder(BitmapSource image, int maxEdge, int quality)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEdge, 320);
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);

        var output = ResizeToLongestEdge(image, maxEdge);
        var converted = new FormatConvertedBitmap(output, PixelFormats.Bgr24, null, 0);
        converted.Freeze();

        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(converted));
        return encoder;
    }

    public static byte[] EncodeJpeg(BitmapSource image)
    {
        using var stream = new MemoryStream();
        CreateJpegEncoder(image, 1600, 85).Save(stream);
        return stream.ToArray();
    }

    public static void SaveJpeg(BitmapSource image, string path, int maxEdge = 1600, int quality = 85)
    {
        var encoder = CreateJpegEncoder(image, maxEdge, quality);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        try
        {
            using (var stream = File.Create(temporaryPath))
            {
                encoder.Save(stream);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public static BitmapSource LoadImage(string path)
    {
        using var stream = File.OpenRead(path);
        return LoadImage(stream);
    }

    public static BitmapSource LoadImage(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg, writable: false);
        return LoadImage(stream);
    }

    private static BitmapSource LoadImage(Stream stream)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static BitmapSource CaptureScreenRegion(int x, int y, int width, int height)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("无法访问当前屏幕，请解锁桌面后重试。");
        }

        var memoryDc = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        try
        {
            memoryDc = CreateCompatibleDC(screenDc);
            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memoryDc == IntPtr.Zero || bitmap == IntPtr.Zero)
            {
                throw new InvalidOperationException("无法分配截图所需的资源，请缩小复盘窗口后重试。");
            }

            var previous = SelectObject(memoryDc, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1))
            {
                throw new InvalidOperationException("无法初始化屏幕截图，请稍后重试。");
            }

            try
            {
                if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, x, y, SourceCopy | CaptureBlt))
                {
                    throw new InvalidOperationException("屏幕截图失败，请尝试退出全屏模式后重试。");
                }
            }
            finally
            {
                SelectObject(memoryDc, previous);
            }

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            if (memoryDc != IntPtr.Zero)
            {
                DeleteDC(memoryDc);
            }

            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }

            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static BitmapSource ResizeToLongestEdge(BitmapSource source, int maxEdge)
    {
        var longestEdge = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longestEdge <= maxEdge)
        {
            return source;
        }

        var scale = maxEdge / (double)longestEdge;
        var resized = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        resized.Freeze();
        return resized;
    }

    private static bool TryGetCaptureBounds(IntPtr window, out NativeRect rect)
    {
        if (!TryGetWindowBounds(window, out rect) || rect.Width < 40 || rect.Height < 40)
        {
            return false;
        }

        var left = GetSystemMetrics(VirtualScreenX);
        var top = GetSystemMetrics(VirtualScreenY);
        return rect.Left >= left && rect.Top >= top &&
            rect.Right <= left + GetSystemMetrics(VirtualScreenWidth) &&
            rect.Bottom <= top + GetSystemMetrics(VirtualScreenHeight);
    }

    private static bool TryGetWindowBounds(IntPtr window, out NativeRect rect)
    {
        try
        {
            if (DwmGetWindowAttribute(
                    window,
                    DwmExtendedFrameBounds,
                    out rect,
                    Marshal.SizeOf<NativeRect>()) == 0)
            {
                return true;
            }
        }
        catch (DllNotFoundException)
        {
            // GetWindowRect is available on older Windows versions.
        }

        return GetWindowRect(window, out rect);
    }

    private static string? GetWindowTitle(IntPtr window)
    {
        var length = GetWindowTextLength(window);
        if (length == 0 && Marshal.GetLastPInvokeError() != 0)
        {
            return null;
        }

        // Reserve an extra character to detect a title growing between the two calls.
        var buffer = new StringBuilder(length + 2);
        var read = GetWindowText(window, buffer, buffer.Capacity);
        if (read > length || (read == 0 && (length > 0 || Marshal.GetLastPInvokeError() != 0)))
        {
            return null;
        }

        return buffer.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr window,
        int attribute,
        out NativeRect value,
        int valueSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr value);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(
        IntPtr destination,
        int destinationX,
        int destinationY,
        int width,
        int height,
        IntPtr source,
        int sourceX,
        int sourceY,
        int operation);
}
