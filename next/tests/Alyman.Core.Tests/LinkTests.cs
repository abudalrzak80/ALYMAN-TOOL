using System.IO.Compression;
using System.Text.Json;
using Alyman.Core.Link;
using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public class McpServerTests
{
    private static McpServer Server(Func<string, JsonElement, LinkAnswer>? call = null) =>
        new("11.37.0", (tool, args, _) => Task.FromResult(call is null ? new LinkAnswer("تمام: " + tool) : call(tool, args)));

    private static async Task<JsonElement> Ask(string line, McpServer? s = null)
    {
        string? reply = await (s ?? Server()).AnswerAsync(line, CancellationToken.None);
        Assert.NotNull(reply);
        Assert.DoesNotContain('\n', reply);          // one message, one line
        return JsonDocument.Parse(reply).RootElement;
    }

    [Theory]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("2024-11-05", "2024-11-05")]
    [InlineData("2099-01-01", "2025-11-25")]
    public async Task The_handshake_agrees_on_a_version(string asked, string given)
    {
        var r = (await Ask("""{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"VERSION","capabilities":{},"clientInfo":{"name":"claude-ai","version":"0.1.0"}}}"""
            .Replace("VERSION", asked, StringComparison.Ordinal))).GetProperty("result");
        Assert.Equal(given, r.GetProperty("protocolVersion").GetString());
        Assert.Equal("alyman", r.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Equal("11.37.0", r.GetProperty("serverInfo").GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Object, r.GetProperty("capabilities").GetProperty("tools").ValueKind);
        Assert.Contains("alyman_check", r.GetProperty("instructions").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_newest_revision_needs_no_handshake()
    {
        const string meta = """{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}""";
        var d = (await Ask("""{"jsonrpc":"2.0","id":"d-1","method":"server/discover","params":""" + meta + "}"));
        Assert.Equal("d-1", d.GetProperty("id").GetString());
        var r = d.GetProperty("result");
        Assert.Equal("complete", r.GetProperty("resultType").GetString());
        Assert.Equal("2026-07-28", r.GetProperty("supportedVersions")[0].GetString());
        Assert.Equal("private", r.GetProperty("cacheScope").GetString());
        Assert.Equal("alyman", r.GetProperty("_meta").GetProperty("io.modelcontextprotocol/serverInfo").GetProperty("name").GetString());
        var l = (await Ask("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":""" + meta + "}")).GetProperty("result");
        Assert.Equal(LinkTools.All.Count, l.GetProperty("tools").GetArrayLength());
        Assert.True(l.TryGetProperty("ttlMs", out _));
    }

    [Fact]
    public async Task A_version_nobody_knows_is_told_which_ones_are()
    {
        var e = (await Ask("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"1900-01-01"}}}""")).GetProperty("error");
        Assert.Equal(-32022, e.GetProperty("code").GetInt32());
        Assert.Equal("1900-01-01", e.GetProperty("data").GetProperty("requested").GetString());
        Assert.Contains("2025-11-25", e.GetProperty("data").GetProperty("supported").EnumerateArray().Select(v => v.GetString()));
    }

    [Fact]
    public async Task Only_the_repair_tool_says_it_changes_something()
    {
        var tools = (await Ask("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")).GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.Equal(["alyman_fix"], tools.Where(t => !t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()).Select(t => t.GetProperty("name").GetString()));
        Assert.All(tools, t => Assert.Equal("object", t.GetProperty("inputSchema").GetProperty("type").GetString()));
        Assert.All(tools, t => Assert.Matches("^[a-z_]{1,64}$", t.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task A_tool_gets_its_arguments_and_Arabic_stays_readable()
    {
        string? line = await Server((t, a) => new LinkAnswer(t + " " + a.GetProperty("lines").GetInt32() + "\n«تعريف»")).AnswerAsync(
            """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"alyman_log","arguments":{"lines":5}}}""", CancellationToken.None);
        Assert.Contains("«تعريف»", line, StringComparison.Ordinal);
        var r = JsonDocument.Parse(line!).RootElement.GetProperty("result");
        Assert.Equal("alyman_log 5\n«تعريف»", r.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.False(r.GetProperty("isError").GetBoolean());
    }

    [Fact]
    public async Task A_read_that_breaks_is_an_answer_not_the_end()
    {
        var r = (await Ask("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"alyman_check"}}""", Server((_, _) => throw new InvalidOperationException("secret path")))).GetProperty("result");
        Assert.True(r.GetProperty("isError").GetBoolean());
        Assert.DoesNotContain("secret", r.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{", -32700)]
    [InlineData("[]", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"resources/list"}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"shell","arguments":{"cmd":"format c:"}}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"alyman_check","arguments":[1]}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call"}""", -32602)]
    public async Task What_makes_no_sense_gets_an_error(string line, int code) =>
        Assert.Equal(code, (await Ask(line)).GetProperty("error").GetProperty("code").GetInt32());

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")]
    [InlineData("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":3}}""")]
    [InlineData("""{"jsonrpc":"2.0","result":{}}""")]
    public async Task A_notification_gets_no_answer(string line) => Assert.Null(await Server().AnswerAsync(line, CancellationToken.None));

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","clientInfo":{"name":"claude-ai","version":"1"}}}""", "claude-ai")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientInfo":{"name":"Claude"}}}}""", "Claude")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", "")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"clientInfo":7,"_meta":3}}""", "")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", null)]
    [InlineData("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", null)]
    public async Task It_tells_when_a_client_arrives(string line, string? name)
    {
        var met = new List<string>();
        await new McpServer("1.0.0", (_, _, _) => throw new InvalidOperationException(), met.Add).AnswerAsync(line, CancellationToken.None);
        Assert.Equal(name is null ? [] : [name], met);
    }

    [Fact]
    public async Task An_older_client_gets_nothing_it_does_not_know()
    {
        // the official client refuses a ping whose answer is not empty
        Assert.Empty((await Ask("""{"jsonrpc":"2.0","id":1,"method":"ping"}""")).GetProperty("result").EnumerateObject());
        Assert.Equal(["tools"], (await Ask("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")).GetProperty("result").EnumerateObject().Select(p => p.Name));
    }
}

public class LinkReportTests
{
    private const string Brom = @"USB\VID_0E8D&PID_0003\5&1A2B3C&0&2";
    private const string Phone = @"USB\VID_04E8&PID_6860&MI_01\R58M12ABCDE";

    private static LinkFacts Facts() => new()
    {
        Version = "11.37.0", Windows = "ويندوز 10", UpdateWords = "عندك آخر نسخة",
        Phones = [new("Samsung MTP/ADB", "SM-A546E", 0, "COM7")],
        Problems =
        [
            DeviceProblem.From("MediaTek USB Port", Brom, 28),
            DeviceProblem.From("Ahmad's Galaxy", Phone, 10),
            DeviceProblem.From("High Definition Audio", @"HDAUDIO\FUNC_01&VEN_10DE\1", 28) with { Minor = DeviceProblem.GpuAudio },
        ],
        Needs = [new(@"USB\VID_1782&PID_4D00\5&9", "Unisoc", "SPD", [@"USB\VID_1782&PID_4D00&REV_0100"], "ما انلقى تعريف", new DateTime(2026, 12, 20), "")],
        Swaps = [new(@"USB\VID_04E8&PID_685D", "سامسونج Download", "SAMSUNG (Samsung)", "WinUSB (Microsoft)")],
        MissingModes = ["Qualcomm EDL"],
        Families = [new("samsung", "Samsung", "", true), new("apple", "Apple", "", false)],
        Notes = [new(new DateTime(2026, 12, 24, 14, 2, 0), true, "خطأ\nسطر", 3)],
    };

    [Fact]
    public void The_text_names_each_problem_with_the_id_that_repairs_it()
    {
        string t = LinkReport.Text(Facts());
        Assert.Contains("[device:" + LinkReport.Tag(Brom) + "] ", t, StringComparison.Ordinal);
        Assert.Contains("رمز 28", t, StringComparison.Ordinal);
        Assert.Contains("[guard:", t, StringComparison.Ordinal);
        Assert.Contains("[driver:samsung]", t, StringComparison.Ordinal);
        Assert.DoesNotContain("[driver:apple]", t, StringComparison.Ordinal);
        Assert.Contains("Qualcomm EDL", t, StringComparison.Ordinal);
        Assert.Contains("×3: خطأ سطر", t, StringComparison.Ordinal);
        Assert.Contains("تنبيهات خفيفة ما بتأثر على الشغل: 1", t, StringComparison.Ordinal);
        Assert.InRange(t.Length, 1, 4000);          // short on purpose: Claude reads it on the technician's account
    }

    [Fact]
    public void It_never_says_whose_phone_it_is()
    {
        string t = LinkReport.Text(Facts()) + string.Join('\n', LinkReport.Offers(Facts()).Select(o => o.Title + o.Id));
        Assert.DoesNotContain("Ahmad", t, StringComparison.Ordinal);
        Assert.DoesNotContain("R58M12ABCDE", t, StringComparison.Ordinal);
    }

    [Fact]
    public void A_healthy_PC_has_nothing_to_offer()
    {
        var f = new LinkFacts { Version = "1", Windows = "w" };
        Assert.Empty(LinkReport.Offers(f));
        Assert.Contains("ما في شي لازم", LinkReport.Text(f), StringComparison.Ordinal);
        Assert.Contains("usb2ser.sys", LinkReport.Text(f with { OldDrivers = "رح تتوقف: MediaTek (usb2ser.sys)" }), StringComparison.Ordinal);
    }

    [Fact]
    public void Ids_become_the_programs_own_jobs_and_nothing_else()
    {
        var f = Facts() with { UpdateReady = "11.38.0" };
        var (fixes, unknown) = LinkReport.Choose(f, ["update", "device:" + LinkReport.Tag(Brom), "repair:mtpfix", "guard:" + LinkReport.Tag(@"USB\VID_04E8&PID_685D")]);
        Assert.Empty(unknown);
        Assert.Equal([("pc.heal", Brom), ("repair", "mtpfix"), ("guard.restore", @"USB\VID_04E8&PID_685D"), ("update", "")], fixes.Select(x => (x.Task, x.Arg)));
        (fixes, unknown) = LinkReport.Choose(f, ["cmd /c del", "driver:apple", "device:000000", "modes"]);
        Assert.Equal(["cmd /c del", "driver:apple", "device:000000"], unknown);
        Assert.Equal("modes", Assert.Single(fixes).Id);
    }

    [Fact]
    public void All_devices_at_once_replaces_each_of_them()
    {
        var (fixes, _) = LinkReport.Choose(Facts(), ["devices", "device:" + LinkReport.Tag(Brom), "devices"]);
        Assert.Equal(("pc.heal", ""), (Assert.Single(fixes).Task, fixes[0].Arg));
        Assert.Contains("(2)", fixes[0].Title, StringComparison.Ordinal);          // the harmless one is not counted
    }

    [Fact]
    public void Every_general_repair_carries_its_warning()
    {
        Assert.Equal(RepairTool.All.Count, LinkReport.General.Count);
        Assert.All(RepairTool.All, t => Assert.Contains(LinkReport.General, g => g.Id == "repair:" + t.Key && g.Warning == t.Warning && g.Restart == t.NeedsRestart));
    }

    [Fact]
    public void A_name_from_a_device_stays_one_short_line()
    {
        Assert.Equal("a b c", LinkReport.Line("a\nb\u2028c"));
        Assert.Equal(new string('x', 90) + "…", LinkReport.Line(new string('x', 500)));
        Assert.Equal(string.Empty, LinkReport.Line("  "));
    }
}

public class LogDigestTests
{
    private static readonly DateTime Day = new(2026, 12, 24);

    [Fact]
    public void The_same_warning_is_told_once_with_its_count()
    {
        string[] lines =
        [
            "09:00:00 [INF] تشغيل", "09:01:00 [WRN] فحص USB بطيء: 5012 ms", "10:01:00 [WRN] فحص USB بطيء: 6100 ms",
            "10:30:00 [ERR] انكسر", "    at Alyman.X()", "11:00:00 [WRN] الكمبيوتر علّق 900 ms · المعالج 3%", "junk",
        ];
        var n = LogDigest.Notes(lines.Select(l => (Day, l)), Day, 8);
        Assert.Equal(2, n.Count);
        Assert.Equal(("انكسر", true, 1), (n[0].Text, n[0].Error, n[0].Count));
        Assert.Equal(("فحص USB بطيء: 6100 ms", false, 2), (n[1].Text, n[1].Error, n[1].Count));
        Assert.Equal(Day.AddHours(10).AddMinutes(1), n[1].Last);
        Assert.Single(LogDigest.Notes(lines.Select(l => (Day, l)), Day.AddHours(10).AddMinutes(20), 8));
        Assert.Single(LogDigest.Notes(lines.Select(l => (Day, l)), Day, 1));
    }

    [Fact]
    public void The_tail_keeps_whole_lines_and_a_limit()
    {
        string[] lines = ["09:00:00 [INF] a", "09:00:01 [ERR] b", "    at X()", "09:00:02 [INF] c"];
        Assert.Equal("    at X()\n09:00:02 [INF] c", LogDigest.Tail(lines, 2, false));
        Assert.Equal("09:00:01 [ERR] b\n    at X()", LogDigest.Tail(lines, 50, true));
        Assert.Equal("09:00:02 [INF] c", LogDigest.Tail(lines, 50, false, maxChars: 20));
        Assert.Equal(string.Empty, LogDigest.Tail([], 50, false));
    }
}

public class FixRunTests
{
    private static readonly LinkFix A = new("a", "أول", "t"), B = new("b", "تاني", "t");
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Nothing_runs_without_a_yes()
    {
        foreach (var (answer, word) in new[] { (Consent.No, "انرفض"), (Consent.NoAnswer, "ما حدا وافق") })
        {
            int ran = 0;
            var f = new FixRun(_ => Task.FromResult(answer), (_, _) => { ran++; return Task.FromResult(JobResult.Done(true)); });
            Assert.True(f.Start([A]));
            var s = await f.StateAsync(Soon, default);
            Assert.True(s.Failed);
            Assert.Contains(word, s.Text, StringComparison.Ordinal);
            Assert.Equal(0, ran);
            Assert.False(f.Active);
        }
    }

    [Fact]
    public async Task A_question_that_cannot_be_shown_is_no_yes()
    {
        int ran = 0;
        var f = new FixRun(_ => throw new InvalidOperationException(), (_, _) => { ran++; return Task.FromResult(JobResult.Done(true)); });
        f.Start([A]);
        Assert.True((await f.StateAsync(Soon, default)).Failed);
        Assert.Equal(0, ran);
    }

    [Fact]
    public async Task One_request_at_a_time_and_a_call_never_waits_too_long()
    {
        var say = new TaskCompletionSource<Consent>();
        var end = new TaskCompletionSource<JobResult>();
        var f = new FixRun(_ => say.Task, (_, log) => { log.Write(LogKind.Progress, "10%"); log.Write(LogKind.Progress, "20%"); return end.Task; });
        Assert.Contains("ما في إصلاح", (await f.StateAsync(Soon, default)).Text, StringComparison.Ordinal);
        Assert.True(f.Start([A]));
        Assert.Contains("الموافقة", (await f.StateAsync(TimeSpan.FromMilliseconds(30), default)).Text, StringComparison.Ordinal);
        Assert.True(f.Active);
        Assert.False(f.Start([B]));
        say.SetResult(Consent.Yes);
        LinkAnswer s;
        for (int i = 0; !(s = await f.StateAsync(TimeSpan.FromMilliseconds(30), default)).Text.Contains("20%", StringComparison.Ordinal) && i < 100; i++) { }
        Assert.Contains("alyman_job", s.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("10%", s.Text, StringComparison.Ordinal);
        end.SetResult(JobResult.Done(true));
        s = await f.StateAsync(Soon, default);
        Assert.Contains("خلص: 1 من 1", s.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("20%", s.Text, StringComparison.Ordinal);
        Assert.True(f.Start([B]));                    // the next one may come now
    }

    [Fact]
    public async Task One_that_breaks_does_not_stop_the_next()
    {
        var f = new FixRun(_ => Task.FromResult(Consent.Yes), (fix, log) =>
        {
            if (fix.Id == "a") throw new IOException("القرص");
            log.Write(LogKind.Ok, "انركّب");
            return Task.FromResult(JobResult.Done(true, restart: true));
        });
        f.Start([A, B]);
        var s = await f.StateAsync(Soon, default);
        Assert.False(s.Failed);
        Assert.Contains("أول: ما نجح", s.Text, StringComparison.Ordinal);
        Assert.Contains("القرص", s.Text, StringComparison.Ordinal);
        Assert.Contains("تاني: نجح، وبده إعادة تشغيل", s.Text, StringComparison.Ordinal);
        Assert.Contains("✔ انركّب", s.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_caller_that_leaves_stops_waiting()
    {
        using var c = new CancellationTokenSource();
        var f = new FixRun(_ => new TaskCompletionSource<Consent>().Task, (_, _) => Task.FromResult(JobResult.Done(true)));
        f.Start([A]);
        var wait = f.StateAsync(TimeSpan.FromMinutes(1), c.Token);
        await c.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        Assert.True(f.Active);
    }
}

public class LinkFilesTests
{
    [Fact]
    public void The_extension_has_all_its_parts_and_is_always_the_same()
    {
        byte[] b = LinkFiles.Bundle();
        Assert.Equal(b, LinkFiles.Bundle());
        using var zip = new ZipArchive(new MemoryStream(b));
        Assert.Equal(["manifest.json", "icon.png", "server/index.js", "server/offline.json"], zip.Entries.Select(e => e.FullName));
        using var r = new StreamReader(zip.GetEntry("manifest.json")!.Open());
        var m = JsonDocument.Parse(r.ReadToEnd()).RootElement;
        Assert.Equal("0.3", m.GetProperty("manifest_version").GetString());
        Assert.Equal(m.GetProperty("server").GetProperty("entry_point").GetString(), m.GetProperty("server").GetProperty("mcp_config").GetProperty("args")[0].GetString()!["${__dirname}/".Length..]);
        Assert.Equal(LinkTools.All.Count, m.GetProperty("tools").GetArrayLength());
        // for a check with Claude's own tool (npx @anthropic-ai/mcpb) and a real client
        if (Environment.GetEnvironmentVariable("ALYMAN_BUNDLE_OUT") is { Length: > 0 } dir)
        {
            File.WriteAllBytes(Path.Combine(dir, LinkFiles.BundleName), b);
            File.WriteAllBytes(Path.Combine(dir, LinkFiles.ScriptName), LinkFiles.Script());
            File.WriteAllBytes(Path.Combine(dir, LinkFiles.OfflineName), LinkFiles.Offline());
        }
    }

    [Fact]
    public void The_script_is_plain_ASCII() => Assert.All(LinkFiles.Script(), b => Assert.InRange(b, 1, 126));

    [Fact]
    public void While_ALYMAN_is_closed_Claude_still_knows_the_tools()
    {
        var o = JsonDocument.Parse(LinkFiles.Offline()).RootElement;
        var hello = JsonDocument.Parse(o.GetProperty("initialize").GetString()!).RootElement;
        Assert.Equal("%V%", hello.GetProperty("protocolVersion").GetString());
        Assert.Equal(LinkTools.All.Count, JsonDocument.Parse(o.GetProperty("tools").GetString()!).RootElement.GetProperty("tools").GetArrayLength());
        foreach (string k in new[] { "closed", "cut" })
        {
            string plain = o.GetProperty(k).GetString()!;
            Assert.True(JsonDocument.Parse(plain).RootElement.GetProperty("isError").GetBoolean());
            var modern = JsonDocument.Parse(o.GetProperty("modern").GetString() + plain[1..]).RootElement;       // as the helpers join them
            Assert.Equal("complete", modern.GetProperty("resultType").GetString());
            Assert.True(modern.GetProperty("isError").GetBoolean());
        }
    }

    private const string Ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", Script = @"C:\ALYMAN\Claude\relay.ps1";

    [Fact]
    public void The_folders_own_servers_stay()
    {
        string mine = """{ "mcpServers": { "other": { "command": "x" } }, "note": 1 }""";
        string both = LinkFiles.AddToMcpJson(mine, Ps, Script)!;
        var s = JsonDocument.Parse(both).RootElement.GetProperty("mcpServers");
        Assert.Equal("x", s.GetProperty("other").GetProperty("command").GetString());
        Assert.Equal(Script, s.GetProperty("alyman").GetProperty("args").EnumerateArray().Last().GetString());
        Assert.Equal(both, LinkFiles.AddToMcpJson(both, Ps, Script));          // written once
        var after = JsonDocument.Parse(LinkFiles.TakeFromMcpJson(both)!).RootElement;
        Assert.False(after.GetProperty("mcpServers").TryGetProperty("alyman", out _));
        Assert.True(after.GetProperty("mcpServers").TryGetProperty("other", out _));
        Assert.Equal(string.Empty, LinkFiles.TakeFromMcpJson(LinkFiles.AddToMcpJson(null, Ps, Script)!));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{ "mcpServers": 5 }""")]
    public void A_file_that_is_not_understood_is_left_alone(string text) => Assert.Null(LinkFiles.AddToMcpJson(text, Ps, Script));
}

public class ClaudeExeTests
{
    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\Claude_19.56994.1.0_x64__pzs8sxrjxfjjc\app\claude.exe", true)]
    [InlineData(@"C:\Users\a\AppData\Local\AnthropicClaude\app-1.0\claude.exe", true)]
    [InlineData(@"C:\Users\a\.local\bin\claude.exe", false)]                                  // Claude Code
    [InlineData(@"C:\Users\a\AppData\Roaming\Claude\claude-code\2.1.0\claude.exe", false)]      // the Code part inside the app
    [InlineData(null, false)]
    public void The_app_is_told_from_Claude_Code(string? path, bool app) => Assert.Equal(app, ClaudeExe.IsApp(path));

    [Fact]
    public void The_packages_own_command_comes_first_and_Claude_Code_never()
    {
        var all = ClaudeExe.Candidates(@"C:\L\", [@"C:\W\Claude_1", @"C:\W\Claude_2"], [@"C:\Users\a\.local\bin\claude.exe", @"D:\WindowsApps\Claude_3\app\claude.exe"]);
        Assert.Equal([@"C:\L\Microsoft\WindowsApps\claude-desktop.exe", @"C:\W\Claude_2\app\claude.exe", @"C:\W\Claude_1\app\claude.exe",
            @"C:\L\AnthropicClaude\claude.exe", @"D:\WindowsApps\Claude_3\app\claude.exe"], all);
    }
}
