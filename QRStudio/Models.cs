using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QRStudio;

public sealed record Options
{
    public string Url { get; init; } = "https://example.com";
    public int Size { get; init; } = 1024;
    public int Border { get; init; } = 4;
    public string Foreground { get; init; } = "#172033";
    public string Secondary { get; init; } = "#087c83";
    public string Background { get; init; } = "#ffffff";
    public string Gradient { get; init; } = "Solid";
    public string Shape { get; init; } = "Square";
    public int ForegroundOpacity { get; init; } = 100;
    public int BackgroundOpacity { get; init; } = 100;
    public bool Transparent { get; init; }
    public string FinderColor { get; init; } = "#172033";
    public string FinderStyle { get; init; } = "Square";
    public int Rotation { get; init; }
    public string LogoPath { get; init; } = "";
    public int LogoSize { get; init; } = 18;
    public int LogoOpacity { get; init; } = 100;
    public bool LogoPlate { get; init; } = true;
    public string PlateColor { get; init; } = "#ffffff";
    public string PlateStyle { get; init; } = "Rounded";
    public string LogoCrop { get; init; } = "Fit";
    public int LogoPadding { get; init; }
    public string ContentType { get; init; } = "URL";
    public string Text { get; init; } = "";
    public string WifiSsid { get; init; } = "";
    public string WifiPassword { get; init; } = "";
    public string WifiSecurity { get; init; } = "WPA";
    public bool WifiHidden { get; init; }
    public string ContactName { get; init; } = "";
    public string ContactPhone { get; init; } = "";
    public string ContactEmail { get; init; } = "";
    public string ContactOrganization { get; init; } = "";
    public string ContactAddress { get; init; } = "";
    public string ContactUrl { get; init; } = "";
    public string Phone { get; init; } = "";
    public string EmailTo { get; init; } = "";
    public string EmailSubject { get; init; } = "";
    public string EmailBody { get; init; } = "";

    public Options KeepContent(Options source) => this with
    {
        ContentType = source.ContentType, Url = source.Url, Text = source.Text,
        WifiSsid = source.WifiSsid, WifiPassword = source.WifiPassword,
        WifiSecurity = source.WifiSecurity, WifiHidden = source.WifiHidden,
        ContactName = source.ContactName, ContactPhone = source.ContactPhone,
        ContactEmail = source.ContactEmail, ContactOrganization = source.ContactOrganization,
        ContactAddress = source.ContactAddress, ContactUrl = source.ContactUrl,
        Phone = source.Phone, EmailTo = source.EmailTo, EmailSubject = source.EmailSubject, EmailBody = source.EmailBody
    };
}

public sealed record Snapshot(Options Options, string Format = "PNG", string Surface = "Checkerboard");

public sealed class EditHistory(Snapshot initial)
{
    private readonly List<Snapshot> states = [initial];
    private int position;
    public bool CanUndo => position > 0;
    public bool CanRedo => position < states.Count - 1;
    public void Push(Snapshot state)
    {
        if (states[position] == state) return;
        states.RemoveRange(position + 1, states.Count - position - 1);
        states.Add(state);
        if (states.Count > 100) states.RemoveAt(0);
        position = states.Count - 1;
    }
    public Snapshot Undo() => states[CanUndo ? --position : position];
    public Snapshot Redo() => states[CanRedo ? ++position : position];
}

public sealed class Settings
{
    public Snapshot Last { get; set; } = new(new());
    public string Theme { get; set; } = "System";
    public Dictionary<string, Snapshot> Templates { get; } = [];
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true
    };
    public static string DefaultPath => Environment.GetEnvironmentVariable("QRSTUDIO_SETTINGS") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QRStudio", "settings.json");

    public static Settings Load(string? path = null)
    {
        var result = new Settings();
        path ??= DefaultPath;
        if (!File.Exists(path))
        {
            // Read the previous Python settings once; never change the original file.
            var candidates = new[] { Path.Combine(AppContext.BaseDirectory, "qr-maker-settings.json"),
                Path.Combine(Environment.CurrentDirectory, "qr-maker-settings.json") };
            path = candidates.FirstOrDefault(File.Exists) ?? path;
        }
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (root is null) return result;
            result.Last = ReadSnapshot(root["last"]);
            var theme = root["theme"]?.GetValue<string>() ?? root["last"]?["theme"]?.GetValue<string>();
            result.Theme = theme is "Light" or "Dark" ? theme : "System";
            if (root["templates"] is JsonObject templates)
                foreach (var (name, node) in templates)
                    if (!string.IsNullOrWhiteSpace(name) && node is JsonObject)
                        result.Templates[name] = ReadSnapshot(node);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { }
        return result;
    }

    private static Snapshot ReadSnapshot(JsonNode? node)
    {
        if (node is not JsonObject obj) return new(new());
        var defaults = JsonSerializer.SerializeToNode(new Options(), Json)!.AsObject();
        if (obj["options"] is JsonObject values)
            foreach (var (name, value) in values)
                if (value is JsonValue v && defaults[name] is JsonValue d && v.GetValueKind() == d.GetValueKind())
                {
                    // Numeric values from damaged settings must not prevent startup.
                    try
                    {
                        if (d.GetValueKind() == JsonValueKind.Number) _ = v.GetValue<int>();
                        defaults[name] = value.DeepClone();
                    }
                    catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException) { }
                }
        var options = defaults.Deserialize<Options>(Json)! with { WifiPassword = "" };
        var format = obj["format"]?.GetValue<string>();
        var surface = obj["surface"]?.GetValue<string>();
        return new(options, format is "PNG" or "SVG" or "WebP" or "JPG" ? format : "PNG",
            surface is "White" or "Charcoal" ? surface : "Checkerboard");
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var safeTemplates = Templates.ToDictionary(x => x.Key,
            x => x.Value with { Options = x.Value.Options with { WifiPassword = "" } });
        var data = new { version = 2, theme = Theme,
            last = Last with { Options = Last.Options with { WifiPassword = "" } }, templates = safeTemplates };
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(data, Json));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
