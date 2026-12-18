using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace QRStudio;

internal static class Program
{
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint processId);
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args.SequenceEqual(["--safe-rendering"]))
        {
            var app = new Application();
            app.DispatcherUnhandledException += (_, e) =>
            {
                MessageBox.Show(e.Exception.Message, "QR Studio", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            return app.Run(new MainWindow());
        }
        AttachConsole(unchecked((uint)-1));
        return RunCommand(args, Console.Out, Console.Error);
    }
    public static int RunCommand(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            if (args.Contains("--help") || args.Contains("-h"))
            {
                output.WriteLine("QRStudio.exe [URL] [-o output.png] [--size 1024] [--color '#172033']\n" +
                    "  --secondary '#087c83' --background '#ffffff' --transparent\n" +
                    "  --gradient Solid|Horizontal|Vertical|Diagonal|Radial\n" +
                    "  --shape Square|Rounded|Dots|Diamond --logo path --verify\n" +
                    "Formats: PNG, SVG, JPG, WebP. Omit arguments to open the desktop app.");
                return 0;
            }
            var options = new Options(); string? url = null; var destination = "my-qr.png"; var verify = false;
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"Missing value for {arg}.");
                int Number() => int.TryParse(Value(), out var n) ? n : throw new ArgumentException($"Invalid number for {arg}.");
                switch (arg)
                {
                    case "-o" or "--output": destination = Value(); break;
                    case "--size": options = options with { Size = Number() }; break;
                    case "--color": var color = Value(); options = options with { Foreground = color, FinderColor = color }; break;
                    case "--secondary": options = options with { Secondary = Value() }; break;
                    case "--background": options = options with { Background = Value() }; break;
                    case "--transparent": options = options with { Transparent = true }; break;
                    case "--gradient": options = options with { Gradient = Value() }; break;
                    case "--shape": options = options with { Shape = Value() }; break;
                    case "--logo": options = options with { LogoPath = Value() }; break;
                    case "--verify": verify = true; break;
                    default:
                        if (arg.StartsWith('-') || url is not null) throw new ArgumentException($"Unknown argument: {arg}");
                        url = arg; break;
                }
            }
            if (url is null) throw new ArgumentException("Provide a URL, or run without arguments to open the desktop app.");
            var design = QrRenderer.Build(options with { Url = url });
            var format = Path.GetExtension(destination);
            var data = QrRenderer.Export(design, format);
            if (verify)
            {
                var result = QrRenderer.Check(data, format, design.Payload, options.Size);
                if (!result.Ok) throw new ArgumentException(result.Message);
            }
            File.WriteAllBytes(destination, data);
            output.WriteLine("Saved " + Path.GetFullPath(destination));
            foreach (var warning in design.Warnings) output.WriteLine(warning);
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or QRCoder.Exceptions.DataTooLongException)
        { error.WriteLine(ex.Message); return 1; }
    }
}
