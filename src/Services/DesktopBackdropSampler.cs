using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace SimpleAutoBackup.Services;

internal static class DesktopBackdropSampler
{
    private const int SamplingOffset = 26;
    private const int SamplingSize = 4;

    public static bool IsBackdropLight(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("The widget window is not available for backdrop sampling.");
        }

        if (!GetWindowRect(handle, out var bounds))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The widget bounds could not be read.");
        }

        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        var halfSample = SamplingSize / 2;
        var candidateAreas = new[]
        {
            new Rectangle(
                bounds.Left - SamplingOffset - halfSample,
                bounds.Top + height / 2 - halfSample,
                SamplingSize,
                SamplingSize),
            new Rectangle(
                bounds.Right + SamplingOffset - halfSample,
                bounds.Top + height / 2 - halfSample,
                SamplingSize,
                SamplingSize),
            new Rectangle(
                bounds.Left + width / 2 - halfSample,
                bounds.Top - SamplingOffset - halfSample,
                SamplingSize,
                SamplingSize),
            new Rectangle(
                bounds.Left + width / 2 - halfSample,
                bounds.Bottom + SamplingOffset - halfSample,
                SamplingSize,
                SamplingSize),
        };
        var screens = Forms.Screen.AllScreens;
        var sampleArea = candidateAreas.FirstOrDefault(area =>
            screens.Any(screen => screen.Bounds.Contains(area)));
        if (sampleArea.IsEmpty)
        {
            throw new InvalidOperationException("No visible desktop area is available around the widget.");
        }

        using var bitmap = new Bitmap(
            SamplingSize,
            SamplingSize,
            PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(
                sampleArea.Location,
                System.Drawing.Point.Empty,
                sampleArea.Size,
                CopyPixelOperation.SourceCopy);
        }

        var luminanceTotal = 0d;
        for (var y = 0; y < SamplingSize; y++)
        {
            for (var x = 0; x < SamplingSize; x++)
            {
                luminanceTotal += GetRelativeLuminance(bitmap.GetPixel(x, y));
            }
        }

        var averageLuminance = luminanceTotal / (SamplingSize * SamplingSize);
        return averageLuminance >= 0.18;
    }

    private static double GetRelativeLuminance(System.Drawing.Color color)
    {
        static double Linearize(byte channel)
        {
            var value = channel / 255d;
            return value <= 0.04045
                ? value / 12.92
                : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R)
            + 0.7152 * Linearize(color.G)
            + 0.0722 * Linearize(color.B);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
