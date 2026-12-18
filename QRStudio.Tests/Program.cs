using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using QRStudio;
using SkiaSharp;

internal static class TestRunner
{
    private static int passed;
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); }
    private static void Test(string name, Action test)
    { test(); passed++; Console.WriteLine("PASS " + name); }
    private static void Roundtrip(Options options, string format = "PNG")
    {
        var design = QrRenderer.Build(options); var data = QrRenderer.Export(design, format);
        var scan = QrRenderer.Check(data, format, design.Payload, options.Size);
        Assert(scan.Ok, $"{options.ContentType}/{options.Shape}/{options.Gradient}/{format}: {scan.Message}");
    }
    [STAThread]
    private static int Main(string[] args)
    {
        var directory = Path.Combine(Path.GetTempPath(), "qrstudio-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Test("Content formats and exact Unicode roundtrips", () =>
            {
                foreach (var options in new[] { new Options(), new Options { ContentType = "Text", Text = "  你好，世界\n🙂 Line 2  " },
                    new Options { ContentType = "Wi-Fi", WifiSsid = "工作室;A:B", WifiPassword = "p;:\"\\", WifiHidden = true },
                    new Options { ContentType = "Contact", ContactName = "王小明", ContactPhone = "+60 12 345 6789", ContactEmail = "a@example.com", ContactOrganization = "A;B,C\nD" },
                    new Options { ContentType = "Phone", Phone = "+60 (12) 345-6789" },
                    new Options { ContentType = "Email", EmailTo = "hello+qr@example.com", EmailSubject = "你好 & ?", EmailBody = "A\nB & C" } }) Roundtrip(options);
            });
            Test("Wi-Fi escaping and open-network passwords", () =>
            {
                var text = Payload.Build(new Options { ContentType = "Wi-Fi", WifiSsid = "A;B:C,D\"E\\F", WifiPassword = "pass;:\"\\", WifiHidden = true });
                Assert(text == "WIFI:T:WPA;S:A\\;B\\:C\\,D\\\"E\\\\F;P:pass\\;\\:\\\"\\\\;H:true;;", text);
                Assert(!Payload.Build(new Options { ContentType = "Wi-Fi", WifiSsid = "Guest", WifiSecurity = "nopass", WifiPassword = "secret" }).Contains("secret"), "Open password leaked");
            });
            Test("vCard folds UTF-8 without breaking Unicode", () =>
            {
                var name = string.Concat(Enumerable.Repeat("张三🙂", 30));
                var text = Payload.Build(new Options { ContentType = "Contact", ContactName = name });
                Assert(text.Split("\r\n").All(line => Encoding.UTF8.GetByteCount(line) <= 75), "vCard line >75 bytes");
                Assert(text.Replace("\r\n ", "").Contains("FN:" + name), "Name changed");
            });
            Test("Validation rejects invalid content and designs", () =>
            {
                foreach (var options in new[] { new Options { Url = "ftp://example.com" }, new Options { Url = "https://bad host" },
                    new Options { ContentType = "Text" }, new Options { ContentType = "Wi-Fi", WifiSsid = "Guest" },
                    new Options { ContentType = "Email", EmailTo = "a@example.com", EmailSubject = "Hi\r\nBcc:x@y.com" },
                    new Options { Size = 20 }, new Options { Foreground = "red" }, new Options { Shape = "Invalid" } })
                {
                    var rejected = false; try { QrRenderer.Build(options); } catch (ArgumentException) { rejected = true; }
                    Assert(rejected, "Invalid input accepted");
                }
                Assert(Payload.NormalizeUrl("localhost:8080/path") == "https://localhost:8080/path", "Host/port normalization failed");
            });
            Test("All presets and export formats decode", () =>
            {
                foreach (var p in QrRenderer.Presets.Values)
                    foreach (var format in new[] { "PNG", "SVG", "JPG", "WebP" })
                        Roundtrip(new Options { Size = 768, Foreground = p.A, Secondary = p.B, Background = p.Bg,
                            FinderColor = p.A, FinderStyle = "Rounded", Gradient = p.Gradient, Shape = p.Shape }, format);
            });
            var logo = Path.Combine(directory, "logo.png");
            using (var bitmap = new SKBitmap(80, 40))
            {
                bitmap.Erase(SKColors.Coral); using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(logo, data.ToArray());
            }
            Test("Logo crops, plates, rotations, gradients and transparency decode", () =>
            {
                var original = File.ReadAllBytes(logo);
                foreach (var crop in new[] { "Fit", "Center crop", "Circle" })
                    foreach (var rotation in new[] { 0, 90, 180, 270 })
                        foreach (var plate in new[] { "Square", "Rounded", "Circle" })
                            Roundtrip(new Options { Size = 768, LogoPath = logo, LogoCrop = crop, LogoPadding = 15,
                                PlateStyle = plate, Rotation = rotation, Transparent = true, Shape = "Rounded", Gradient = "Diagonal" }, rotation == 90 ? "SVG" : "PNG");
                Assert(File.ReadAllBytes(logo).SequenceEqual(original), "Original logo changed");
                foreach (var shape in QrRenderer.Shapes) Roundtrip(new Options { Shape = shape, Size = 512 });
                foreach (var gradient in QrRenderer.Gradients) Roundtrip(new Options { Gradient = gradient, Size = 512 });
            });
            Test("Dense Unicode content and large exports", () =>
            {
                Roundtrip(new Options { Url = "https://example.com/" + string.Concat(Enumerable.Repeat("details/", 70)) + "?name=caf%C3%A9",
                    Size = 1536, Gradient = "Radial", Shape = "Dots", LogoPath = logo });
                var design = QrRenderer.Build(new Options { Size = 4096, Transparent = true });
                using var bitmap = SKBitmap.Decode(QrRenderer.Export(design, "PNG"));
                Assert(bitmap.Width == 4096 && bitmap.GetPixel(0, 0).Alpha == 0, "4K/alpha not preserved");
                using var jpg = SKBitmap.Decode(QrRenderer.Export(design, "JPG"));
                Assert(jpg.GetPixel(0, 0).Red > 250 && jpg.GetPixel(0, 0).Alpha == 255, "JPEG fallback not white");
                Assert(!QrRenderer.Check(QrRenderer.Export(design, "PNG"), "PNG", "different payload").Ok, "Mismatch accepted");
            });
            Test("Settings migrate, ignore invalid types, and never persist Wi-Fi passwords", () =>
            {
                var path = Path.Combine(directory, "settings.json");
                File.WriteAllText(path, """{"last":{"options":{"url":"example.org","size":"bad","text":null},"theme":"Dark","format":"SVG"},"templates":{"Ocean":{"options":{"shape":"Rounded"}}}}""");
                var settings = Settings.Load(path);
                Assert(settings.Last.Options.Url == "example.org" && settings.Last.Options.Size == 1024 && settings.Last.Format == "SVG" && settings.Theme == "Dark", "Legacy settings not migrated");
                settings.Last = new(new Options { ContentType = "Wi-Fi", WifiSsid = "Guest", WifiPassword = "super-secret-123" });
                settings.Templates["private"] = settings.Last; settings.Save(path);
                Assert(!File.ReadAllText(path).Contains("super-secret-123"), "Password persisted");
                Assert(Settings.Load(path).Last.Options.WifiSsid == "Guest", "Settings did not roundtrip");
                File.WriteAllText(path, "bad json"); Assert(Settings.Load(path).Last.Options == new Options(), "Corrupt settings not handled");
            });
            Test("Templates preserve all content and history branches", () =>
            {
                var content = new Options { ContentType = "Wi-Fi", WifiSsid = "Guest", WifiPassword = "session-only" };
                var design = new Options { Shape = "Dots", LogoCrop = "Circle" };
                var applied = design.KeepContent(content);
                Assert(applied.WifiPassword == "session-only" && applied.Shape == "Dots", "Template overwrote content");
                var a = new Snapshot(content); var b = new Snapshot(applied); var c = b with { Format = "SVG" };
                var h = new EditHistory(a); h.Push(b); Assert(h.Undo() == a && h.CanRedo, "Undo failed");
                h.Push(c); Assert(!h.CanRedo && h.Undo() == a, "History branch failed");
                for (var i = 0; i < 120; i++) h.Push(a with { Options = content with { Size = 256 + i } });
                var undoCount = 0; while (h.CanUndo) { h.Undo(); undoCount++; }
                Assert(undoCount == 99, "History not bounded");
            });
            Test("CLI exports, verifies, and reports argument errors", () =>
            {
                var path = Path.Combine(directory, "cli.svg"); var output = new StringWriter(); var error = new StringWriter();
                Assert(QRStudio.Program.RunCommand(["example.com", "-o", path, "--verify", "--shape", "Rounded"], output, error) == 0 && File.Exists(path), error.ToString());
                Assert(QRStudio.Program.RunCommand(["example.com", "--size", "NaN"], output, error) == 1, "Invalid CLI size accepted");
                Assert(QRStudio.Program.RunCommand(["--help"], output, error) == 0, "Help failed");
            });
            Test("WPF window initializes with theme resources", () =>
            {
                Environment.SetEnvironmentVariable("QRSTUDIO_SETTINGS", Path.Combine(directory, "ui-settings.json"));
                var window = new MainWindow();
                Assert(window.Title == "QR Studio", "Window failed to initialize");
                Assert(((System.Windows.Controls.Button)window.FindName("ExportButton")).Content?.ToString() == "导出文件", "XAML text encoding is damaged");
                window.Close();
            });
            Console.WriteLine($"{passed} test groups passed."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Directory.Delete(directory, true); }
    }
}
