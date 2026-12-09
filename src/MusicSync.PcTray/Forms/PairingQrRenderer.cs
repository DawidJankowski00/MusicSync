using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using QRCoder;

namespace MusicSync.PcTray.Forms;

/// <summary>
/// Renderuje ostry czarno-biały kod QR (z cichym marginesem) na <see cref="Bitmap"/>
/// do wyświetlenia w oknie konfiguracji WinForms.
/// </summary>
internal static class PairingQrRenderer
{
    public static Bitmap Render(string payload, int pixelsPerModule = 4, int quietZoneModules = 2)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixelsPerModule, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(quietZoneModules);

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;

        // QRCodeData.ModuleMatrix zawsze zawiera własny quiet zone 4 modułów z CreateQrCode;
        // usuwamy go nie zmieniając, albo dokładamy co najmniej żądany margines gdy potrzebny.
        var moduleCount = matrix.Count;
        var extraMargin = quietZoneModules;
        var size = (moduleCount + extraMargin * 2) * pixelsPerModule;

        var bitmap = new Bitmap(size, size, PixelFormat.Format24bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.Clear(Color.White);

            for (var y = 0; y < moduleCount; y++)
            {
                var row = matrix[y];
                for (var x = 0; x < moduleCount; x++)
                {
                    if (!row[x])
                    {
                        continue;
                    }

                    graphics.FillRectangle(
                        Brushes.Black,
                        (x + extraMargin) * pixelsPerModule,
                        (y + extraMargin) * pixelsPerModule,
                        pixelsPerModule,
                        pixelsPerModule);
                }
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
