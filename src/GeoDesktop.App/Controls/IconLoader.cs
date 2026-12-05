using System.Drawing.Drawing2D;

namespace GeoDesktop.UI.Controls;

/// <summary>Carica .ico/.png, genera icone con iniziali colorate o fornisce icone da un catalogo interno.</summary>
internal static class IconLoader
{
    // Catalogo interno di icone geometriche predefinite (chiave -> tipo/disegno)
    public static readonly IReadOnlyDictionary<string, string> StockIcons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["stock:map"] = "Mappa",
        ["stock:data"] = "Dati",
        ["stock:chart"] = "Grafico",
        ["stock:gears"] = "Impostazioni",
        ["stock:cube"] = "3D / Modello",
        ["stock:terminal"] = "Console"
    };

    public static Image? TryLoad(string? path, int size)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        // Se è un'icona di stock del catalogo interno
        if (path.StartsWith("stock:", StringComparison.OrdinalIgnoreCase))
        {
            return CreateStockIcon(path, size);
        }

        if (!File.Exists(path)) return null;

        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            if (string.Equals(Path.GetExtension(path), ".ico", StringComparison.OrdinalIgnoreCase))
            {
                using var icon = new Icon(stream, new Size(size, size));
                return icon.ToBitmap();
            }

            using var source = Image.FromStream(stream);
            return FitInto(source, size);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or OutOfMemoryException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static Image DefaultIcon(int size)
    {
        using var icon = new Icon(SystemIcons.Application, new Size(size, size));
        return icon.ToBitmap();
    }

    /// <summary>Genera un'icona grafica con l'iniziale del nome e uno sfondo colorato deterministico.</summary>
    public static Image CreateInitialIcon(string text, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // Colore di sfondo basato sull'hash del testo per coerenza visiva
        int hash = Math.Abs(text?.GetHashCode() ?? 0);
        Color[] palette = [
            Color.FromArgb(51, 102, 153),   // Blu scuro
            Color.FromArgb(70, 130, 180),   // Steel Blue
            Color.FromArgb(46, 139, 87),    // Sea Green
            Color.FromArgb(112, 128, 144),  // Slate Gray
            Color.FromArgb(184, 134, 11),   // Dark Goldenrod
            Color.FromArgb(123, 104, 238)   // Medium Slate Blue
        ];
        Color bg = palette[hash % palette.Length];

        using var brushBg = new SolidBrush(bg);
        g.FillEllipse(brushBg, 2, 2, size - 4, size - 4); // Sfondo circolare moderno

        using var font = new Font("Segoe UI", size * 0.42f, FontStyle.Bold);
        using var brushText = new SolidBrush(Color.White);
        var initial = string.IsNullOrWhiteSpace(text) ? "?" : text[..1].ToUpper();

        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(initial, font, brushText, new RectangleF(0, 0, size, size), sf);

        return bmp;
    }

    private static Image CreateStockIcon(string key, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var bgBrush = new SolidBrush(Color.FromArgb(64, 64, 64));
        g.FillRectangle(bgBrush, 0, 0, size, size);

        using var pen = new Pen(Color.White, 2f);
        switch (key.ToLowerInvariant())
        {
            case "stock:map":
                g.DrawRectangle(pen, 6, 6, size - 12, size - 12);
                g.DrawLine(pen, 6, size / 2, size - 6, size / 2);
                break;
            case "stock:data":
                g.DrawLine(pen, 8, 8, size - 8, 8);
                g.DrawLine(pen, 8, size / 2, size - 8, size / 2);
                g.DrawLine(pen, 8, size - 8, size - 8, size - 8);
                break;
            case "stock:chart":
                g.FillRectangle(Brushes.LightBlue, 8, size - 16, 4, 10);
                g.FillRectangle(Brushes.LightGreen, 14, size - 22, 4, 16);
                g.FillRectangle(Brushes.Orange, 20, size - 26, 4, 20);
                break;
            default:
                g.DrawEllipse(pen, 6, 6, size - 12, size - 12);
                break;
        }
        return bmp;
    }

    private static Bitmap FitInto(Image source, int size)
    {
        var scale = Math.Min((float)size / source.Width, (float)size / source.Height);
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.SmoothingMode = SmoothingMode.HighQuality;
        graphics.DrawImage(source, (size - width) / 2, (size - height) / 2, width, height);
        return bitmap;
    }
}