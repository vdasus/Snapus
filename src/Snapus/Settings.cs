using System.Globalization;
using System.Text;

namespace Snapus;

/// <summary>Snapus.ini: parsing, writing, location and hotkey syntax. Pure logic, no Win32 calls.</summary>
internal sealed record Settings
{
    public const string FILE_NAME = "Snapus.ini";
    public const uint MOD_ALT = 1;
    public const uint MOD_CONTROL = 2;
    public const uint MOD_SHIFT = 4;
    public const uint MOD_WIN = 8;

    public static readonly float[] LineWidths = [2f, 4f, 8f];
    public static readonly float[] TextSizes = [16f, 24f, 36f];

    public string Hotkey { get; set; } = "PrintScreen";
    public string LastFolder { get; set; } = "";
    /// <summary>Colours are 0xRRGGBB.</summary>
    public uint Color { get; set; } = 0xE53935;
    public uint CustomColor { get; set; } = 0x808080;
    /// <summary>Selection outline and the active toolbar buttons.</summary>
    public uint AccentColor { get; set; } = 0x1E88E5;
    public uint[] CustomColors { get; set; } = Enumerable.Repeat(0xFFFFFFu, 16).ToArray();
    /// <summary>Index into LineWidths and TextSizes.</summary>
    public int Size { get; set; } = 1;
    public bool BorderOn { get; set; }
    public uint BorderWidth { get; set; } = 2;
    /// <summary>Gap colour right of a narrower appended piece (0xRRGGBB); null: the piece's edge colour.</summary>
    public uint? AppendFill { get; set; }

    /// <summary>Icons instead of words on the tool and Undo buttons.</summary>
    public bool ToolbarIcons { get; set; } = true;

    public bool Equals(Settings? other) =>
        other is not null && Hotkey == other.Hotkey && LastFolder == other.LastFolder && Color == other.Color
        && CustomColor == other.CustomColor && AccentColor == other.AccentColor && CustomColors.SequenceEqual(other.CustomColors) && Size == other.Size
        && BorderOn == other.BorderOn && BorderWidth == other.BorderWidth && AppendFill == other.AppendFill
        && ToolbarIcons == other.ToolbarIcons;

    public override int GetHashCode() => HashCode.Combine(Hotkey, LastFolder, Color, Size, BorderOn, BorderWidth);

    private static uint? ParseColor(string v)
    {
        var h = v.Trim().TrimStart('#');
        return h.Length == 6 && uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var c) ? c : null;
    }

    private static bool? ParseBool(string v) => v.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "yes" or "on" => true,
        "0" or "false" or "no" or "off" => false,
        _ => null,
    };

    /// <summary>Unknown keys and invalid values are ignored; the default stays.</summary>
    public static Settings Parse(string text)
    {
        var s = new Settings();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#' or '[')
                continue;
            var eq = line.IndexOf('=');
            if (eq < 0)
                continue;
            var v = line[(eq + 1)..].Trim();
            switch (line[..eq].Trim().ToLowerInvariant())
            {
                case "hotkey" when ParseHotkey(v) is not null: s.Hotkey = v; break;
                case "lastfolder": s.LastFolder = v; break;
                case "color": s.Color = ParseColor(v) ?? s.Color; break;
                case "customcolor": s.CustomColor = ParseColor(v) ?? s.CustomColor; break;
                case "accentcolor": s.AccentColor = ParseColor(v) ?? s.AccentColor; break;
                case "customcolors":
                    var parts = v.Split(',');
                    for (var i = 0; i < Math.Min(16, parts.Length); i++)
                        s.CustomColors[i] = ParseColor(parts[i]) ?? s.CustomColors[i];
                    break;
                case "size" when int.TryParse(v, out var n) && n is >= 1 and <= 3: s.Size = n - 1; break;
                case "border": s.BorderOn = ParseBool(v) ?? s.BorderOn; break;
                case "toolbar": s.ToolbarIcons = !v.Equals("text", StringComparison.OrdinalIgnoreCase); break;
                case "appendfill": s.AppendFill = ParseColor(v); break;
                case "borderwidth" when uint.TryParse(v, out var w) && w is >= 1 and <= 64: s.BorderWidth = w; break;
            }
        }
        return s;
    }

    public string ToIni()
    {
        var sb = new StringBuilder();
        sb.Append("[Snapus]\r\n");
        sb.Append("; Modifiers Ctrl, Alt, Shift, Win joined with +; key PrintScreen, Pause, F1-F24, A-Z or 0-9.\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Hotkey={Hotkey}\r\n");
        sb.Append(";Hotkey=Ctrl+Shift+S\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"LastFolder={LastFolder}\r\n");
        sb.Append(";LastFolder=C:\\Users\\Public\\Pictures\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Color=#{Color:X6}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"CustomColor=#{CustomColor:X6}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"AccentColor=#{AccentColor:X6}\r\n");
        sb.Append("CustomColors=").Append(string.Join(",", CustomColors.Select(c => $"#{c:X6}"))).Append("\r\n");
        sb.Append("; Line width and text size: 1, 2 or 3.\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Size={Size + 1}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Border={(BorderOn ? 1 : 0)}\r\n");
        sb.Append(";Border=1\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"BorderWidth={BorderWidth}\r\n");
        sb.Append("; Append: colour right of a narrower piece; auto takes the colour of the piece's right edge.\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"AppendFill={(AppendFill is { } f ? $"#{f:X6}" : "auto")}\r\n");
        sb.Append(";AppendFill=#FFFFFF\r\n");
        sb.Append("; Toolbar buttons: icons or text.\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Toolbar={(ToolbarIcons ? "icons" : "text")}\r\n");
        sb.Append(";Toolbar=text\r\n");
        return sb.ToString();
    }

    /// <summary>
    /// <see cref="ToIni"/> merged into an existing file: known keys get the current values in place,
    /// comments and unknown lines stay, keys the file lacks are appended. With <paramref name="loaded"/>,
    /// only keys whose value differs from it are rewritten, so values the file got elsewhere stay.
    /// </summary>
    public string MergeInto(string existing, Settings? loaded = null)
    {
        if (existing.Trim().Length == 0)
            return ToIni();
        static string? Key(string line)
        {
            var t = line.Trim();
            var eq = t.IndexOf('=');
            return t.Length == 0 || t[0] is ';' or '#' or '[' || eq < 0 ? null : t[..eq].Trim().ToLowerInvariant();
        }
        static Dictionary<string, string> Lines(Settings s) => s.ToIni().Split("\r\n").Where(l => Key(l) is not null).ToDictionary(l => Key(l)!);
        var fresh = Lines(this);
        var old = loaded is null ? null : Lines(loaded);
        var used = new HashSet<string>();
        var lines = existing.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList();
        for (var i = 0; i < lines.Count; i++)
            if (Key(lines[i]) is { } k && fresh.TryGetValue(k, out var line))
            {
                if (old is null || old[k] != line)
                    lines[i] = line;
                used.Add(k);
            }
        lines.AddRange(fresh.Where(f => !used.Contains(f.Key)).Select(f => f.Value));
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>Snapus.ini next to the exe if it exists or can be created there; otherwise in %APPDATA%\Snapus.</summary>
    public static string? ChoosePath(string exeDir, string? appData, Func<string, bool> exists, Func<string, bool> canCreate)
    {
        var local = Path.Combine(exeDir, FILE_NAME);
        if (exists(local) || canCreate(local))
            return local;
        return appData is null ? null : Path.Combine(appData, "Snapus", FILE_NAME);
    }

    /// <summary>"Ctrl+Shift+PrintScreen" -> (modifiers, virtual key).</summary>
    public static (uint Mods, uint Vk)? ParseHotkey(string s)
    {
        uint mods = 0;
        uint? vk = null;
        foreach (var part in s.Split('+'))
        {
            var p = part.Trim().ToLowerInvariant();
            switch (p)
            {
                case "ctrl" or "control": mods |= MOD_CONTROL; continue;
                case "alt": mods |= MOD_ALT; continue;
                case "shift": mods |= MOD_SHIFT; continue;
                case "win": mods |= MOD_WIN; continue;
            }
            if (vk is not null)
                return null;
            if (p is "printscreen" or "prtsc" or "print")
                vk = 0x2C;
            else if (p == "pause")
                vk = 0x13;
            else if (p.Length == 1 && char.IsAsciiLetterOrDigit(p[0]))
                vk = char.ToUpperInvariant(p[0]);
            else if (p.StartsWith('f') && uint.TryParse(p[1..], out var n) && n is >= 1 and <= 24)
                vk = 0x6F + n;
            else
                return null;
        }
        return vk is null ? null : (mods, vk.Value);
    }
}
