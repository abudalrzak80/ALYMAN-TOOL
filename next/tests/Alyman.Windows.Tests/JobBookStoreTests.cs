using Alyman.Core.Reports;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>The customers' log on a real disk: what a power cut or another program does to it never costs a line of it.</summary>
public sealed class JobBookStoreTests
{
    private static string NewStation() => Directory.CreateTempSubdirectory("alyman-jobs-").FullName;
    private static VisitFile Add(VisitFile f, string model, DateTime at) => JobBook.Observe(f, at, [new SeenPhone("VID_04E8&PID_6860", "Samsung", "MTP", model)]);

    [Fact]
    public void A_log_zeroed_by_a_power_cut_comes_back_from_its_copy()
    {
        string root = NewStation();
        try
        {
            JobBookStore.Change(root, f => Add(f, "SM-A546E", new DateTime(2026, 12, 20, 10, 0, 0)));
            string file = Path.Combine(JobBookStore.Folder(root), JobBook.FileName);
            string good = File.ReadAllText(file);
            File.WriteAllBytes(file, new byte[good.Length]);                   // what NTFS leaves after the power went
            var back = JobBookStore.Read(root);
            Assert.Equal("SM-A546E", Assert.Single(back.Visits).Model);
            Assert.Contains("نسخة سليمة", JobBookStore.Notice, StringComparison.Ordinal);
            Assert.Single(Directory.EnumerateFiles(ShopFiles.Copies(root), "*damaged*"));       // and the damaged one is kept
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_log_held_by_another_program_is_never_written_over()
    {
        string root = NewStation();
        try
        {
            JobBookStore.Change(root, f => Add(f, "SM-A546E", new DateTime(2026, 12, 20, 10, 0, 0)));
            string file = Path.Combine(JobBookStore.Folder(root), JobBook.FileName);
            string before = File.ReadAllText(file);
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<ShopFileBusyException>(() => JobBookStore.ChangeByHand(root, f => Add(f, "RMX3941", new DateTime(2026, 12, 20, 12, 0, 0))));
                JobBookStore.Change(root, f => Add(f, "RMX3941", new DateTime(2026, 12, 20, 12, 0, 0)));      // the program itself: nothing is thrown, nothing lost
            }
            Assert.Equal(before, File.ReadAllText(file));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
