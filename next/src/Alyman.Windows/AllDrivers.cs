using System.Globalization;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// «عرّف كل شي»: one button that gives a driver to every connected phone, to every mode a phone can come in, and to every
/// part of this PC that has none (see <see cref="OneButton"/> for what it never touches). The parts are looked up on the
/// internet while the phones are being served, so nothing waits that need not.
/// </summary>
public static class AllDrivers
{
    /// <summary>A chipset's driver makes new parts appear, and those need drivers too.</summary>
    private const int Rounds = 3;

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>What is without a driver now, by name, and how many phone modes are ready. Read from this PC alone: a moment.</summary>
    public static (IReadOnlyList<(string Name, bool Phone)> Todo, int ModesReady, int ModesAll) Look()
    {
        var problems = Real(PcInfo.Problems());
        var known = problems.Select(p => p.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plain = OneButton.Lacking(PcCatalog.ReadParts()).Where(p => !known.Contains(p.InstanceId));
        var modes = ModeDriverStore.Status();
        return ([.. problems.Select(p => (Called(p), IsPhone(p))), .. plain.Select(p => (p.Name, false))], modes.Count(m => m.Ready), modes.Count);
    }

    /// <param name="busy">Why nothing may be installed now (a flashing tool is open), or null; asked again before every stage.</param>
    public static async Task<JobResult> RunAsync(string stationRoot, Func<string?> busy, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(busy);
        ArgumentNullException.ThrowIfNull(log);
        var steps = new JobSteps(log, OneButton.Steps);
        var links = new List<JobLink>();
        bool restart = false;
        string? stopped = null;
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<PcLook>? looking = null;
        void Add(JobResult r) { restart |= r.RestartNeeded; links.AddRange(r.Links.Where(l => links.Count < 4 && l.Kind == "url" && !links.Contains(l))); }
        void MayGoOn()
        {
            ct.ThrowIfCancellationRequested();
            if ((stopped = busy()) is not null) throw new InvalidOperationException(stopped);
        }
        try
        {
            log.Write(LogKind.Head, "عرّف كل شي: الكمبيوتر وكل الجوالات");
            steps.Begin(OneButton.Look);
            var online = NetStickDoctor.ReachableAsync(ct);
            var (parts, before) = await Task.Run(() => (PcCatalog.ReadParts(), Real(PcInfo.Problems())), ct).ConfigureAwait(false);
            var lacking = OneButton.Lacking(parts);
            bool net = await online.ConfigureAwait(false);
            var phones = before.Where(IsPhone).ToList();
            var broken = before.Select(p => p.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            log.Write(LogKind.Info, N(parts.Count) + " جهاز بالكمبيوتر، بلا تعريف شغّال " + N(broken.Count) + " (منها جوالات " + N(phones.Count) + ")");
            if (!net) log.Write(LogKind.Warn, "ما في إنترنت: بستعمل التعاريف الموجودة عندك بس (الخزنة، مجلد Drivers، وأدوات الكمبيوتر)");
            steps.End(OneButton.Look, net ? StepState.Done : StepState.Warn, (broken.Count == 0 ? "ما في جهاز بلا تعريف" : N(broken.Count) + " بلا تعريف") + (net ? string.Empty : " · ما في إنترنت"));

            // the internet's answer for the PC's parts is fetched meanwhile; its lines come when it is their turn
            var held = new HeldLog(log);
            if (net && lacking.Count > 0) looking = PcDriverUpdates.LookAsync(lacking, held, ends.Token);

            MayGoOn();
            steps.Begin(OneButton.Phones, phones.Count == 0 ? string.Empty : "عم عرّف " + N(phones.Count) + "…");
            if (phones.Count > 0) Add(await AutoHealer.HealTheseAsync(stationRoot, phones.Select(p => p.InstanceId).ToList(), net, log, ct).ConfigureAwait(false));
            int well = await Task.Run(() => phones.Count(p => Works(p.InstanceId)), ct).ConfigureAwait(false);
            steps.End(OneButton.Phones, well == phones.Count ? StepState.Done : StepState.Warn, phones.Count == 0 ? "ما في جوال موصول بلا تعريف" : "تعرّف " + N(well) + " من " + N(phones.Count));

            MayGoOn();
            steps.Begin(OneButton.Modes, "عم جهّز تعريف كل وضع…");
            var modes = await ModeDriverStore.PrepareAllAsync(stationRoot, net, again: false, (n, all) => steps.Begin(OneButton.Modes, N(n) + " من " + N(all)), log, ct).ConfigureAwait(false);
            steps.End(OneButton.Modes, modes.Offline && modes.Missing.Count > 0 ? StepState.Warn : StepState.Done,
                "جاهز " + N(modes.Ready + modes.Added) + " من " + N(modes.All) + (modes.Added > 0 ? " (انضاف هلّق " + N(modes.Added) + ")" : string.Empty));

            MayGoOn();
            steps.Begin(OneButton.Pc, lacking.Count == 0 ? string.Empty : "عم دوّر على تعريف " + N(lacking.Count) + "…");
            held.Release();
            var pc = await PcAsync(stationRoot, looking, net, repair: true, MayGoOn, s => steps.Begin(OneButton.Pc, s), log, ct).ConfigureAwait(false);
            looking = null;
            Add(pc.Result);
            broken.UnionWith(pc.Broken);
            steps.End(OneButton.Pc, pc.Failed == 0 ? StepState.Done : StepState.Warn, pc.Given + pc.Failed == 0 ? "كل القطع معرّفة" : "أخدت تعريفها " + N(pc.Given) + (pc.Failed > 0 ? " · ما لقيت لـ " + N(pc.Failed) : string.Empty));

            steps.Begin(OneButton.Check);
            var (left, others, now) = await Task.Run(() =>
            {
                DeviceProps.WaitInstalls(TimeSpan.FromSeconds(20));
                var after = PcInfo.Problems().Where(p => p.Minor is null).ToList();
                return (after.Where(p => OneButton.MayHeal(p.Code)).ToList(), after.Where(p => !OneButton.MayHeal(p.Code)).ToList(), broken.Count(Works));
            }, ct).ConfigureAwait(false);
            restart |= others.Any(p => AutoHeal.ActionFor(p.Code) == HealAction.Reboot);
            var result = new AllResult(DateTime.Now, now + pc.Screens, modes.Ready + modes.Added, modes.Added, modes.All, left.Select(Called).Distinct(StringComparer.Ordinal).Take(12).ToList(), restart, net);
            AppSettings.Change(stationRoot, s => s with { All = result });
            log.Write(left.Count == 0 ? LogKind.Ok : LogKind.Warn, OneButton.Say(result));
            foreach (var p in others) log.Write(LogKind.Note, "مو مشكلة تعريف: " + Called(p) + " (" + p.Meaning + ")" + (p.Fix.Length > 0 ? ": " + p.Fix : string.Empty));
            if (restart) log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر ليكمّل التعريف");
            steps.End(OneButton.Check, left.Count == 0 ? StepState.Done : StepState.Warn, left.Count == 0 ? "كل شي معرّف" : "ضل " + N(left.Count) + " بلا تعريف");
            return new JobResult(left.Count == 0, restart, links);
        }
        catch (InvalidOperationException) when (stopped is not null)
        {
            log.Write(LogKind.Warn, stopped);
            return new JobResult(false, restart, links);
        }
        finally
        {
            steps.Stop("توقّفت هون");
            await ends.CancelAsync().ConfigureAwait(false);
            if (looking is not null)
                try { await looking.ConfigureAwait(false); }
#pragma warning disable CA1031 // nobody waits for its answer any more
                catch (Exception e) { AppLog.Info("البحث عن تعاريف القطع توقّف: " + e.Message); }
#pragma warning restore CA1031
        }
    }

    /// <summary>How the PC's own parts came out.</summary>
    /// <param name="Broken">Every part that had no working driver, also those that appeared on the way.</param>
    /// <param name="Screens">Screens that ran on Windows' plain driver and have their maker's now.</param>
    internal sealed record PcOutcome(JobResult Result, int Given, int Failed, int Screens, IReadOnlySet<string> Broken);

    /// <summary>Gives this PC's own parts their drivers: what was found for them on the internet, then what the shop has.</summary>
    /// <param name="first">The search for the parts that lack one now, when it is already on its way.</param>
    /// <param name="repair">Also mend what has a driver that does not work, and try the shop's own ones (not on a customer's PC).</param>
    internal static async Task<PcOutcome> PcAsync(string stationRoot, Task<PcLook>? first, bool net, bool repair, Action mayGoOn, Action<string> tell, IJobLog log, CancellationToken ct)
    {
        var links = new List<JobLink>();
        var looked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mended = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var broken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool restart = false;
        void Add(JobResult r) { restart |= r.RestartNeeded; links.AddRange(r.Links.Where(l => l.Kind == "url")); }
        async Task Heal(IReadOnlyList<string> ids, bool web)
        {
            if (ids.Count == 0) return;
            mayGoOn();
            mended.UnionWith(ids);
            Add(await AutoHealer.HealTheseAsync(stationRoot, ids, web, log, ct).ConfigureAwait(false));
        }
        for (int round = 0; round < Rounds; round++)
        {
            var lacking = (await Task.Run(() => OneButton.Lacking(PcCatalog.ReadParts()), ct).ConfigureAwait(false)).Where(p => !looked.Contains(p.InstanceId)).ToList();
            foreach (var p in lacking) (p.Code != 0 ? broken : plain).Add(p.InstanceId);
            if (lacking.Count == 0 && first is null) break;
            // a driver that is there but does not run: often only its entry is damaged, and nothing has to be downloaded
            if (repair) await Heal(lacking.Where(p => p.Code is not (0 or 28)).Select(p => p.InstanceId).ToList(), web: false).ConfigureAwait(false);
            if (!net) break;
            tell("عم دوّر على تعريف " + N(Math.Max(1, lacking.Count)) + "…");
            var look = first is not null ? await first.ConfigureAwait(false) : await PcDriverUpdates.LookAsync(lacking, log, ct).ConfigureAwait(false);
            first = null;
            if (!look.Reached) { log.Write(LogKind.Warn, "ما قدرت أوصل لمكتبة مايكروسوفت ولا لويندوز أبديت: تأكد من الإنترنت"); break; }
            looked.UnionWith(look.Parts);
            var still = await Task.Run(() => OneButton.Lacking(PcCatalog.ReadParts()), ct).ConfigureAwait(false);
            var chosen = OneButton.Pick(look.Found, still);
            if (chosen.Count == 0) { if (lacking.All(p => looked.Contains(p.InstanceId))) break; continue; }
            mayGoOn();
            tell("عم ركّب " + N(chosen.Count) + ": " + string.Join("، ", chosen.Select(u => u.ClassName).Distinct(StringComparer.Ordinal).Take(4)) + "…");
            Add(await PcDriverUpdates.InstallAsync(stationRoot, chosen, log, ct).ConfigureAwait(false));
            await Task.Run(() => DeviceProps.WaitInstalls(TimeSpan.FromSeconds(60)), ct).ConfigureAwait(false);
            if (chosen.Any(u => u.Class.Equals("Net", StringComparison.OrdinalIgnoreCase))) await CatalogFetcher.WaitOnlineAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
        }
        if (repair)
        {
            // whatever still has a mark: with all steps when nobody asked for it yet, else only with what the shop has
            var rest = (await Task.Run(() => Real(PcInfo.Problems()), ct).ConfigureAwait(false)).Where(p => !IsPhone(p)).Select(p => p.InstanceId).ToList();
            broken.UnionWith(rest);
            if (rest.Count > 0) tell("عم جرّب الموجود عندك لـ " + N(rest.Count) + "…");
            await Heal(rest.Where(id => looked.Contains(id) && !mended.Contains(id)).ToList(), web: false).ConfigureAwait(false);
            await Heal(rest.Where(id => !looked.Contains(id)).ToList(), web: net).ConfigureAwait(false);
        }
        // a driver that waits for a restart is there; a part that is gone is neither
        var (given, failed, screens) = await Task.Run(() =>
        {
            var codes = broken.Select(DeviceProps.Look).OfType<DeviceProps.NameAndCode>().Select(d => d.Code).ToList();
            return (codes.Count(c => !OneButton.MayHeal(c)), codes.Count(OneButton.MayHeal), plain.Count(id => DeviceProps.Part(id) is { Code: 0 } p && !OneButton.IsLacking(p)));
        }, ct).ConfigureAwait(false);
        return new PcOutcome(new JobResult(failed == 0, restart, links), given + screens, failed, screens, broken);
    }

    private static List<DeviceProblem> Real(IReadOnlyList<DeviceProblem> all) => all.Where(p => p.Minor is null && OneButton.MayHeal(p.Code)).ToList();

    private static bool IsPhone(DeviceProblem p) => p.Phone is not null || OneButton.IsPhone(p.InstanceId, []);

    private static bool Works(string instanceId) => DeviceProps.Look(instanceId) is { Code: 0 };

    private static string Called(DeviceProblem p) => p.Phone?.Label ?? (p.Name.Length > 0 ? p.Name : Alyman.Core.Devices.UsbIds.Default.Describe(p.InstanceId) ?? "جهاز بلا اسم");
}
