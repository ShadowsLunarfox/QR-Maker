using System.Globalization;
using System.IO;
using System.Text;
using QRCoder;
using SkiaSharp;
using Svg.Skia;
using ZXing;
using ZXing.Common;

namespace QRStudio;

public sealed record Design(Options Options, string Payload, string Svg, int Version, int Modules, string[] Warnings);
public sealed record ScanResult(bool Ok, string Message);

public static class QrRenderer
{
    public static readonly string[] Shapes = ["Square", "Rounded", "Dots", "Diamond"];
    public static readonly string[] Gradients = ["Solid", "Horizontal", "Vertical", "Diagonal", "Radial"];
    public static readonly Dictionary<string, (string A, string B, string Bg, string Gradient, string Shape)> Presets = new()
    {
        ["Classic"] = ("#172033", "#172033", "#ffffff", "Solid", "Square"),
        ["Ocean"] = ("#123b83", "#087c83", "#ffffff", "Diagonal", "Rounded"),
        ["Violet"] = ("#492b89", "#963b82", "#ffffff", "Vertical", "Rounded"),
        ["Ember"] = ("#78204c", "#a54a16", "#fffaf5", "Diagonal", "Dots"),
        ["Forest"] = ("#143d35", "#34723b", "#f9fcf8", "Radial", "Rounded"),
        ["Midnight"] = ("#132039", "#3a4d76", "#edf2ff", "Horizontal", "Diamond")
    };
    private static readonly Dictionary<string, (bool[][] Matrix, int Version)> Cache = [];
    private static string F(double x) => x.ToString("0.#####", CultureInfo.InvariantCulture);
    public static string Color(string value)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$"))
            throw new ArgumentException($"颜色 {value} 无效，请使用 #123456 格式。");
        return value;
    }
    private static void Range(int value, int min, int max, string name)
    {
        if (value < min || value > max) throw new ArgumentException($"{name}必须在 {min}–{max} 之间。");
    }
    public static Design Build(Options o)
    {
        var payload = Payload.Build(o);
        Range(o.Size, 256, 4096, "图片尺寸"); Range(o.Border, 4, 12, "留白");
        Range(o.ForegroundOpacity, 10, 100, "前景不透明度"); Range(o.BackgroundOpacity, 0, 100, "背景不透明度");
        Range(o.LogoSize, 8, 24, "Logo 大小"); Range(o.LogoOpacity, 0, 100, "Logo 不透明度"); Range(o.LogoPadding, 0, 30, "Logo 内边距");
        foreach (var color in new[] { o.Foreground, o.Secondary, o.Background, o.FinderColor, o.PlateColor }) Color(color);
        if (!Shapes.Contains(o.Shape) || !Gradients.Contains(o.Gradient) || o.FinderStyle is not ("Square" or "Rounded") ||
            o.PlateStyle is not ("Square" or "Rounded" or "Circle") || o.LogoCrop is not ("Fit" or "Center crop" or "Circle") ||
            o.Rotation is not (0 or 90 or 180 or 270)) throw new ArgumentException("请选择有效的形状、渐变、裁切或旋转选项。");
        (bool[][] Matrix, int Version) encoded;
        lock (Cache)
        {
            if (!Cache.TryGetValue(payload, out encoded))
            {
                using var generator = new QRCodeGenerator();
                using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.H, forceUtf8: true,
                    utf8BOM: false, eciMode: QRCodeGenerator.EciMode.Utf8);
                var side = data.ModuleMatrix.Count - 8; // QRCoder includes a four-module quiet zone.
                var matrix = Enumerable.Range(0, side).Select(y => Enumerable.Range(0, side)
                    .Select(x => data.ModuleMatrix[y + 4][x + 4]).ToArray()).ToArray();
                encoded = (matrix, data.Version);
                if (Cache.Count >= 16) Cache.Remove(Cache.Keys.First());
                Cache[payload] = encoded;
            }
        }
        var n = encoded.Matrix.Length;
        var cells = n + 2 * o.Border;
        var b = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{o.Size}\" height=\"{o.Size}\" viewBox=\"0 0 {cells} {cells}\">\n");
        b.Append("<title>QR Studio</title>\n");
        var fill = o.Foreground;
        if (o.Gradient != "Solid")
        {
            var stops = $"<stop stop-color=\"{o.Foreground}\"/><stop offset=\"1\" stop-color=\"{o.Secondary}\"/>";
            var gradient = o.Gradient == "Radial"
                ? $"<radialGradient id=\"ink\" gradientUnits=\"userSpaceOnUse\" cx=\"{F(cells / 2d)}\" cy=\"{F(cells / 2d)}\" r=\"{F(cells / 2d)}\">{stops}</radialGradient>"
                : $"<linearGradient id=\"ink\" gradientUnits=\"userSpaceOnUse\" x1=\"0\" y1=\"0\" x2=\"{(o.Gradient == "Vertical" ? 0 : cells)}\" y2=\"{(o.Gradient == "Horizontal" ? 0 : cells)}\">{stops}</linearGradient>";
            b.Append($"<defs>{gradient}</defs>\n"); fill = "url(#ink)";
        }
        if (!o.Transparent) b.Append($"<rect width=\"{cells}\" height=\"{cells}\" fill=\"{o.Background}\" fill-opacity=\"{F(o.BackgroundOpacity / 100d)}\"/>\n");
        b.Append($"<g transform=\"rotate({o.Rotation} {F(cells / 2d)} {F(cells / 2d)})\">\n");
        var modules = new StringBuilder(); var structure = new StringBuilder();
        var squareModules = new StringBuilder(); var squareStructure = new StringBuilder();
        var finders = new[] { (X: 0, Y: 0), (X: n - 7, Y: 0), (X: 0, Y: n - 7) };
        var align = AlignmentPositions(encoded.Version, n);
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                if (!encoded.Matrix[y][x] || finders.Any(f => x >= f.X && x < f.X + 7 && y >= f.Y && y < f.Y + 7)) continue;
                var protect = x is 6 or 8 || y is 6 or 8 || align.Any(cx => align.Any(cy => Math.Abs(x - cx) <= 2 && Math.Abs(y - cy) <= 2)) ||
                    (encoded.Version >= 7 && ((x >= n - 11 && y < 6) || (y >= n - 11 && x < 6)));
                if (protect || o.Shape == "Square")
                    (protect ? squareStructure : squareModules).Append($"M{x + o.Border} {y + o.Border}h1v1h-1z");
                else modules.Append(Shape(o.Shape, x + o.Border, y + o.Border, 1, .27));
            }
        // One filled path avoids antialias seams between adjacent square modules.
        modules.Append($"<path d=\"{squareModules}\"/>");
        structure.Append($"<path d=\"{squareStructure}\"/>");
        foreach (var (fx, fy) in finders)
        {
            var x = fx + o.Border; var y = fy + o.Border; var r = o.FinderStyle == "Rounded" ? .8 : 0;
            structure.Append($"<path fill-rule=\"evenodd\" d=\"{RoundedPath(x, y, 7, r)} {RoundedPath(x + 1, y + 1, 5, r * .6)}\"/>");
            structure.Append(Shape(o.FinderStyle, x + 2, y + 2, 3, r > 0 ? .4 : 0));
        }
        b.Append($"<g fill=\"{fill}\" fill-opacity=\"{F(o.ForegroundOpacity / 100d)}\">{modules}</g>\n");
        b.Append($"<g fill=\"{o.FinderColor}\" fill-opacity=\"{F(o.ForegroundOpacity / 100d)}\">{structure}</g>\n");
        if (o.LogoPath.Length > 0)
        {
            var side = n * o.LogoSize / 100d; var start = (cells - side) / 2;
            if (o.LogoPlate) b.Append($"<g fill=\"{o.PlateColor}\">{Shape(o.PlateStyle, start, start, side, side * .17)}</g>");
            var padding = o.LogoPlate ? (o.PlateStyle == "Circle" ? .16 : .13) : 0;
            var fitted = side * (1 - 2 * padding);
            var png = ProcessLogo(o);
            b.Append($"<image x=\"{F((cells - fitted) / 2)}\" y=\"{F((cells - fitted) / 2)}\" width=\"{F(fitted)}\" height=\"{F(fitted)}\" opacity=\"{F(o.LogoOpacity / 100d)}\" xlink:href=\"data:image/png;base64,{Convert.ToBase64String(png)}\"/>");
        }
        b.Append("</g></svg>");
        var warnings = new List<string>();
        var bg = SKColor.Parse(o.Background);
        var colors = new[] { SKColor.Parse(o.Foreground), SKColor.Parse(o.FinderColor) }.ToList();
        if (o.Gradient != "Solid")
        {
            var a = SKColor.Parse(o.Foreground); var c = SKColor.Parse(o.Secondary);
            for (var i = 0; i <= 8; i++) colors.Add(new SKColor((byte)(a.Red + (c.Red - a.Red) * i / 8),
                (byte)(a.Green + (c.Green - a.Green) * i / 8), (byte)(a.Blue + (c.Blue - a.Blue) * i / 8)));
        }
        if (colors.Any(c => Contrast(Blend(c, bg, o.ForegroundOpacity / 100d), bg) < 3)) warnings.Add("对比度偏低，建议使用更深的二维码颜色和浅色背景。");
        if (o.Transparent || o.BackgroundOpacity < 100) warnings.Add("透明二维码需要放在浅色、纯色表面上。");
        if (o.ForegroundOpacity < 80) warnings.Add("前景不透明度较低，可能影响扫码。");
        if (o.LogoPath.Length > 0 && o.LogoSize > 20) warnings.Add("Logo 较大，建议缩小至 18–20%。");
        if (o.Size / (double)cells < 4) warnings.Add("内容较密集，建议增大导出尺寸。");
        return new(o, payload, b.ToString(), encoded.Version, n, warnings.ToArray());
    }

    private static int[] AlignmentPositions(int version, int n)
    {
        if (version == 1) return [];
        var count = version / 7 + 2;
        var step = version == 32 ? 26 : (version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var result = new int[count]; result[0] = 6;
        for (int i = count - 1, pos = n - 7; i >= 1; i--, pos -= step) result[i] = pos;
        return result;
    }
    private static string RoundedPath(double x, double y, double size, double r) =>
        $"M{F(x + r)} {F(y)}h{F(size - 2 * r)}q{F(r)} 0 {F(r)} {F(r)}v{F(size - 2 * r)}q0 {F(r)} {F(-r)} {F(r)}h{F(-size + 2 * r)}q{F(-r)} 0 {F(-r)} {F(-r)}v{F(-size + 2 * r)}q0 {F(-r)} {F(r)} {F(-r)}z";
    private static string Shape(string shape, double x, double y, double size, double radius = 0)
    {
        if (shape == "Dots" || shape == "Circle") return $"<circle cx=\"{F(x + size / 2)}\" cy=\"{F(y + size / 2)}\" r=\"{F(size / 2)}\"/>";
        if (shape == "Diamond") return $"<path d=\"M{F(x + size / 2)} {F(y)}l{F(size / 2)} {F(size / 2)}l{F(-size / 2)} {F(size / 2)}l{F(-size / 2)} {F(-size / 2)}z\"/>";
        return $"<rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(size)}\" height=\"{F(size)}\" rx=\"{F(shape == "Rounded" ? radius : 0)}\"/>";
    }
    private static SKColor Blend(SKColor c, SKColor bg, double a) => new((byte)(c.Red * a + bg.Red * (1 - a)),
        (byte)(c.Green * a + bg.Green * (1 - a)), (byte)(c.Blue * a + bg.Blue * (1 - a)));
    private static double Contrast(SKColor a, SKColor b)
    {
        static double L(SKColor c)
        {
            static double Channel(byte x) => x / 255d <= .04045 ? x / 255d / 12.92 : Math.Pow((x / 255d + .055) / 1.055, 2.4);
            return .2126 * Channel(c.Red) + .7152 * Channel(c.Green) + .0722 * Channel(c.Blue);
        }
        var x = L(a); var y = L(b); return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }
    private static byte[] ProcessLogo(Options o)
    {
        using var stream = File.OpenRead(o.LogoPath);
        using var codec = SKCodec.Create(stream) ?? throw new ArgumentException("无法读取 Logo，请选择 PNG、JPG 或 WebP 图片。");
        if ((long)codec.Info.Width * codec.Info.Height > 64_000_000) throw new ArgumentException("Logo 图片过大，请缩小后再使用。");
        using var source = SKBitmap.Decode(codec) ?? throw new ArgumentException("Logo 图片已损坏。");
        using var surface = SKSurface.Create(new SKImageInfo(512, 512));
        var canvas = surface.Canvas; canvas.Clear(SKColors.Transparent);
        var pad = 512 * o.LogoPadding / 100f;
        var rect = new SKRect(pad, pad, 512 - pad, 512 - pad);
        var scale = o.LogoCrop == "Fit" ? Math.Min(rect.Width / source.Width, rect.Height / source.Height) :
            Math.Max(rect.Width / source.Width, rect.Height / source.Height);
        var w = source.Width * scale; var h = source.Height * scale;
        canvas.ClipRect(rect);
        if (o.LogoCrop == "Circle") { using var builder = new SKPathBuilder(); builder.AddOval(rect); using var circle = builder.Detach(); canvas.ClipPath(circle, antialias: true); }
        using var paint = new SKPaint { IsAntialias = true };
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect((512 - w) / 2, (512 - h) / 2, (512 + w) / 2, (512 + h) / 2),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        using var snapshot = surface.Snapshot(); using var data = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        return (data ?? throw new IOException("图片编码失败。")).ToArray();
    }

    public static SKBitmap Rasterize(string svg, int size, bool white = false)
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(svg));
        using var renderer = new SKSvg();
        var picture = renderer.Load(source) ?? throw new ArgumentException("无法渲染二维码。");
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        surface.Canvas.Clear(white ? SKColors.White : SKColors.Transparent);
        surface.Canvas.Scale(size / picture.CullRect.Width, size / picture.CullRect.Height);
        surface.Canvas.DrawPicture(picture);
        using var image = surface.Snapshot(); return SKBitmap.FromImage(image);
    }
    public static byte[] Export(Design design, string format, int? size = null)
    {
        format = format.TrimStart('.').ToUpperInvariant();
        if (format == "SVG") return Encoding.UTF8.GetBytes(design.Svg);
        if (format is not ("PNG" or "JPG" or "JPEG" or "WEBP")) throw new ArgumentException("请选择 PNG、SVG、JPG 或 WebP 格式。");
        using var bitmap = Rasterize(design.Svg, size ?? design.Options.Size, format is "JPG" or "JPEG");
        using var image = SKImage.FromBitmap(bitmap);
        using var pixels = bitmap.PeekPixels();
        using var data = format == "WEBP"
            ? pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 100))
            : image.Encode(format is "JPG" or "JPEG" ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 98);
        return (data ?? throw new IOException("图片编码失败。")).ToArray();
    }
    public static ScanResult Check(byte[] data, string format, string expected, int svgSize = 1024)
    {
        using var source = format.TrimStart('.').Equals("SVG", StringComparison.OrdinalIgnoreCase)
            ? Rasterize(Encoding.UTF8.GetString(data), svgSize, true) : SKBitmap.Decode(data);
        if (source is null) return new(false, "无法读取导出图片。");
        using var surface = SKSurface.Create(new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        surface.Canvas.Clear(SKColors.White); surface.Canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        using var image = surface.Snapshot(); using var bitmap = SKBitmap.FromImage(image);
        var reader = new BarcodeReaderGeneric { AutoRotate = true, Options = new DecodingOptions
            { TryHarder = true, PossibleFormats = [BarcodeFormat.QR_CODE], CharacterSet = "UTF-8" } };
        var result = reader.Decode(bitmap.Bytes, bitmap.Width, bitmap.Height, RGBLuminanceSource.BitmapFormat.RGBA32);
        if (result is null) return new(false, "扫码检查未通过。请加深颜色、缩小 Logo 或增大图片尺寸。");
        return result.Text == expected ? new(true, "扫码检查通过，内容完全一致。") : new(false, "扫码结果与输入内容不一致，请调整设计。");
    }
}
