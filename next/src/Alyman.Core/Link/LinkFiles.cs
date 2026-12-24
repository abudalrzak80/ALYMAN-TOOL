using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Alyman.Core.Link;

/// <summary>
/// What Claude needs on its side. Claude's apps start a small helper and talk to it; ALYMAN itself runs as
/// administrator, so they cannot start it. The helper only carries lines between Claude and the ALYMAN that already
/// runs, and holds no logic: the extension (.mcpb, for the app; its Node comes with Claude) and a PowerShell script
/// (for Code sessions in ALYMAN's folder, by .mcp.json). Both are written by the program itself.
/// </summary>
public static class LinkFiles
{
    /// <summary>Changes only when the helper does: a new ALYMAN never asks for the extension to be installed again.</summary>
    public const string HelperVersion = "1.0.0";

    public const string BundleName = "ALYMAN.mcpb", ScriptName = "relay.ps1", OfflineName = "offline.json";

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static byte[] Resource(string name)
    {
        using var s = typeof(LinkFiles).Assembly.GetManifestResourceStream("Alyman.link." + name) ?? throw new InvalidOperationException("missing resource " + name);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>The PowerShell helper (plain ASCII, so Windows PowerShell reads it whatever the PC's language).</summary>
    public static byte[] Script() => Resource("relay.ps1");

    /// <summary>
    /// What the helper answers by itself while ALYMAN is closed: who it is and its tools (so Claude still knows them),
    /// and one sentence in place of any result. Each value is ready JSON; %V% stands for the protocol version.
    /// </summary>
    public static byte[] Offline()
    {
        var me = new McpServer(HelperVersion, (_, _, _) => throw new InvalidOperationException());
        var hello = me.Hello(null);
        hello["protocolVersion"] = "%V%";
        static JsonObject Sorry(string text) => McpServer.Said(new LinkAnswer(text, true));
        var o = new JsonObject
        {
            ["versions"] = new JsonArray(McpServer.Legacy.Select(v => (JsonNode)v).ToArray()),
            ["initialize"] = McpServer.Write(hello),
            ["tools"] = McpServer.Write(McpServer.ToolList()),
            ["closed"] = McpServer.Write(Sorry("اليمان مسكّر، أو الربط مع Claude مطفي فيه. خلّي صاحب المحل يفتح ALYMAN ← «حول البرنامج» ← «الربط مع Claude»، وبعدها جرّب من جديد")),
            ["cut"] = McpServer.Write(Sorry("اليمان سكّر قبل ما يجاوب (ممكن عم يتحدّث أو يعيد تشغيل حاله). جرّب من جديد بعد نص دقيقة")),
            // put before the first field of a result for a client of the newest revision
            ["modern"] = McpServer.Write(me.Extra())[..^1] + ",",
        };
        return new UTF8Encoding(false).GetBytes(o.ToJsonString(Pretty));
    }

    /// <summary>The extension's description, as Claude shows it before it is installed.</summary>
    public static string Manifest()
    {
        var o = new JsonObject
        {
            ["manifest_version"] = "0.3",
            ["name"] = McpServer.Name,
            ["display_name"] = "ALYMAN TOOL",
            ["version"] = HelperVersion,
            ["description"] = "اليمان على هالكمبيوتر: بيخلّي Claude يشوف التعاريف الناقصة والمشاكل، ويصلّحها بعد موافقتك.",
            ["long_description"] = "بيوصل Claude ببرنامج ALYMAN الشغّال على نفس الكمبيوتر. القراءة: الأجهزة يلي فيها مشكلة، التعاريف الناقصة، وسجل البرنامج، بدون أسماء زباين ولا IMEI. "
                + "الإصلاح: بس إصلاحات ALYMAN نفسه، وكل مرة بكبسة «موافق» على شاشة الكمبيوتر. ما في اتصال بالإنترنت ولا منفذ مفتوح.",
            ["author"] = new JsonObject { ["name"] = "ALYMAN" },
            ["icon"] = "icon.png",
            ["server"] = new JsonObject
            {
                ["type"] = "node",
                ["entry_point"] = "server/index.js",
                ["mcp_config"] = new JsonObject { ["command"] = "node", ["args"] = new JsonArray("${__dirname}/server/index.js"), ["env"] = new JsonObject() },
            },
            ["tools"] = new JsonArray(LinkTools.All.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["description"] = t.Title }).ToArray()),
            ["compatibility"] = new JsonObject { ["platforms"] = new JsonArray("win32"), ["runtimes"] = new JsonObject { ["node"] = ">=16.0.0" } },
        };
        return o.ToJsonString(Pretty);
    }

    /// <summary>The extension Claude installs by a double click. The same bytes every time, so it is written only once.</summary>
    public static byte[] Bundle()
    {
        using var m = new MemoryStream();
        using (var zip = new ZipArchive(m, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] bytes)
            {
                var e = zip.CreateEntry(name, CompressionLevel.Optimal);
                e.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var s = e.Open();
                s.Write(bytes);
            }
            Add("manifest.json", new UTF8Encoding(false).GetBytes(Manifest()));
            Add("icon.png", Resource("icon.png"));
            Add("server/index.js", Resource("relay.js"));
            Add("server/" + OfflineName, Offline());
        }
        return m.ToArray();
    }

    /// <summary>
    /// ALYMAN's entry in the folder's .mcp.json, beside whatever else is there. Null when the file is not readable
    /// JSON: someone's own file is never overwritten.
    /// </summary>
    public static string? AddToMcpJson(string? existing, string powershell, string script)
    {
        if (Parse(existing) is not { } root) return null;
        if (root["mcpServers"] is not JsonObject servers)
        {
            if (root["mcpServers"] is not null) return null;
            root["mcpServers"] = servers = new JsonObject();
        }
        servers[McpServer.Name] = new JsonObject
        {
            ["type"] = "stdio",
            ["command"] = powershell,
            ["args"] = new JsonArray("-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script),
        };
        return root.ToJsonString(Pretty) + "\n";
    }

    /// <summary>The file without ALYMAN's entry; empty when nothing else is in it (it can go), null when it is not readable JSON.</summary>
    public static string? TakeFromMcpJson(string existing)
    {
        if (Parse(existing) is not { } root) return null;
        if (root["mcpServers"] is not JsonObject servers) return root.Count == 0 ? string.Empty : existing;
        servers.Remove(McpServer.Name);
        if (servers.Count == 0) root.Remove("mcpServers");
        return root.Count == 0 ? string.Empty : root.ToJsonString(Pretty) + "\n";
    }

    private static JsonObject? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        try { return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject; }
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
    }
}
