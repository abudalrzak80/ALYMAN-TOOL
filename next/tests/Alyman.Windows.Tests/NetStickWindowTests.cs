using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using Alyman.App;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>The stick's window as it looks on other people's PCs: really on the screen, with parts this PC does not have.</summary>
public sealed class NetStickWindowTests
{
    private static PcPart Card(string id, string cc, int code, string name = "Network Controller", string cls = "") =>
        new(id + @"\3&11583659&0&E0", name, cls, string.Empty, [id, id.Split("&SUBSYS")[0], id.Split("&SUBSYS")[0] + "&CC_" + cc], code, string.Empty, string.Empty, string.Empty, null, code == 0 ? "oem1.inf" : string.Empty);

    /// <summary>A stick with one network driver nobody signed.</summary>
    private static string Stick(DateTime made)
    {
        string root = Directory.CreateTempSubdirectory("alyman-window-").FullName;
        string dir = Path.Combine(root, NetStick.DriversName, "Realtek-LAN_10.0_00000000");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "rt.inf"), """
            [Version]
            Signature = "$Windows NT$"
            Class = Net
            ClassGUID = {4d36e972-e325-11ce-bfc1-08002be10318}
            CatalogFile = rt.cat
            DriverVer = 05/24/2024,10.72.524.2024
            [Manufacturer]
            %R% = R, NTamd64.10.0
            [R.NTamd64.10.0]
            %R% = R, PCI\VEN_10EC&DEV_8168
            [Strings]
            R = "Realtek"
            """);
        File.WriteAllText(Path.Combine(root, NetStick.ManifestName), NetStick.Write(new StickManifest(1, made, "11.40.0", string.Empty, [])));
        return root;
    }

    private static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => All(x).Prepend(x));
    private static bool Shows(Control form, string text) => All(form).Any(c => c.Visible && c.Text.Contains(text, StringComparison.Ordinal));
    private static Button? Button(Control form, string text) => All(form).OfType<Button>().FirstOrDefault(b => b.Visible && b.Text == text);

    private static async Task Until(Func<bool> ok, string what)
    {
        for (int i = 0; i < 600 && !ok(); i++) await Task.Delay(100);
        Assert.True(ok(), what);
    }

    private static void OnScreen(Func<NetStickForm> make, string picture, Func<NetStickForm, Task> play)
    {
        ExceptionDispatchInfo? bad = null;
        var t = new Thread(() =>
        {
            using var form = make();
            form.Shown += async (_, _) =>
            {
                try { await Until(() => form.Idle, "the first look ends"); await play(form); await Picture(form, picture); }
#pragma warning disable CA1031 // handed to the test's own thread
                catch (Exception e) { bad = ExceptionDispatchInfo.Capture(e); }
#pragma warning restore CA1031
                finally { Application.ExitThread(); }
            };
            Application.Run(form);
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromMinutes(3)), "the window closed");
        bad?.Throw();
    }

    private static async Task Picture(NetStickForm form, string name)
    {
        if (Environment.GetEnvironmentVariable("ALYMAN_SHOTS") is not { Length: > 0 } dir) return;
        form.TopMost = true;
        form.Activate();
        await Task.Delay(600);
        using var bmp = new Bitmap(form.Width, form.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(form.Location, Point.Empty, form.Size);
        Directory.CreateDirectory(dir);
        bmp.Save(Path.Combine(dir, name + ".png"));
    }

    [Fact]
    public void A_pc_without_network_gets_its_card_offered_and_a_driver_nobody_signed_is_refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        string stick = Stick(DateTime.Now);
        try
        {
            var lan = Card(@"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16", "020000", 28);
            var wifi = Card(@"PCI\VEN_14C3&DEV_7999&SUBSYS_E0BC105B&REV_00", "028000", 28);
            OnScreen(() => new NetStickForm(stick, () => [lan, wifi], _ => Task.FromResult(false)), "stick-missing", async form =>
            {
                Assert.True(Shows(form, "لقيت كرت شبكة واحد بلا تعريف"), string.Join('\n', All(form).Select(c => c.Text)));
                Assert.True(Shows(form, "MediaTek"));
                Assert.True(Shows(form, "مو عالفلاشة"));
                Assert.True(Shows(form, "ما في إنترنت"));
                Assert.Null(Button(form, "كمّل باقي التعاريف"));
                Assert.Equal(@"PCI\VEN_14C3&DEV_7999&SUBSYS_E0BC105B&REV_00", Assert.Single(NetStickStore.ReadNeeds(stick)).Ids[0]);
                Button(form, "ركّب التعاريف")!.PerformClick();
                await Until(() => form.Idle && Shows(form, "توقيع مايكروسوفت عليه مش سليم"), "the unsigned driver is refused");
                Assert.True(NetStickStore.ReadNeeds(stick).Single(n => n.Ids[0].Contains("10EC", StringComparison.Ordinal)).Tried);
            });
        }
        finally { Directory.Delete(stick, recursive: true); }
    }

    [Fact]
    public void Once_the_card_works_the_window_leads_to_the_wifi_and_then_to_the_rest()
    {
        if (!OperatingSystem.IsWindows()) return;
        string stick = Stick(DateTime.Now.AddYears(1));                       // this PC's clock is a year behind
        bool online = false;
        try
        {
            var wifi = Card(@"PCI\VEN_8086&DEV_2723&SUBSYS_00848086&REV_1A", "028000", 0, "Intel(R) Wi-Fi 6 AX200 160MHz", "Net");
            OnScreen(() => new NetStickForm(stick, () => [wifi], _ => Task.FromResult(online)), "stick-online", async form =>
            {
                Assert.True(Shows(form, "كرت الشبكة شغّال"));
                Assert.True(Shows(form, "ساعة الكمبيوتر غلط"));
                Assert.NotNull(Button(form, "افتح شبكات الواي فاي"));
                Assert.Null(Button(form, "ركّب التعاريف"));
                online = true;                                               // somebody joined a network: noticed without a click
                await Until(() => Button(form, "كمّل باقي التعاريف") is not null, "the rest is offered once online");
                Assert.Null(Button(form, "افتح شبكات الواي فاي"));
                Assert.True(Shows(form, "الإنترنت شغّال"));
            });
        }
        finally { Directory.Delete(stick, recursive: true); }
    }
}
