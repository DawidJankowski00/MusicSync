using System.Drawing.Drawing2D;
using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray;

/// <summary>
/// Ikony stanu rysowane w kodzie (pomarańczowy akcent aplikacji z kropką stanu), więc w repozytorium nie ma
/// plików binarnych: działa = zielona kropka, uruchamianie = szara, ostrzeżenie = żółta, błąd = czerwona.
/// </summary>
internal sealed class TrayIcons : IDisposable
{
    private static readonly Color Accent = Color.FromArgb(0xFF, 0x8A, 0x00);

    private readonly Dictionary<TrayIconKind, Icon> _icons = new();

    public Icon Get(TrayIconKind kind)
    {
        if (!_icons.TryGetValue(kind, out var icon))
        {
            icon = Draw(kind);
            _icons[kind] = icon;
        }

        return icon;
    }

    public void Dispose()
    {
        foreach (var icon in _icons.Values)
        {
            icon.Dispose();
        }

        _icons.Clear();
    }

    private static Icon Draw(TrayIconKind kind)
    {
        var size = SystemInformation.SmallIconSize.Width;
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // Okrągłe tło z nutą.
            using (var background = new SolidBrush(Accent))
            {
                g.FillEllipse(background, 0, 0, size - 1, size - 1);
            }

            using (var note = new Font("Segoe UI Symbol", size * 0.55f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var white = new SolidBrush(Color.White))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString("♪", note, white, new RectangleF(0, 0, size, size), format);
            }

            // Kropka stanu w prawym dolnym rogu.
            var dot = Math.Max(5, size * 7 / 16);
            using var dotBrush = new SolidBrush(StateColor(kind));
            using var outline = new Pen(Color.Black, 1);
            g.FillEllipse(dotBrush, size - dot - 1, size - dot - 1, dot, dot);
            g.DrawEllipse(outline, size - dot - 1, size - dot - 1, dot, dot);
        }

        var handle = bitmap.GetHicon();
        try
        {
            // Kopia ikony jest niezależna od uchwytu, który zaraz zwalniamy.
            using var fromHandle = Icon.FromHandle(handle);
            return (Icon)fromHandle.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }

    private static Color StateColor(TrayIconKind kind) => kind switch
    {
        TrayIconKind.Running => Color.FromArgb(0x2E, 0xC4, 0x5A),
        TrayIconKind.Warning => Color.FromArgb(0xFF, 0xD0, 0x2E),
        TrayIconKind.Error => Color.FromArgb(0xE5, 0x39, 0x35),
        _ => Color.FromArgb(0x9E, 0x9E, 0x9E)
    };

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr handle);
    }
}
