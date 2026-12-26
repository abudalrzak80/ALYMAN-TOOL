using Alyman.App;

namespace Alyman.Windows.Tests;

public sealed class BrowserLoaderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("alyman-loader-").FullName;

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    [Fact]
    public void The_file_is_put_there_whole_and_a_changed_or_deleted_one_is_made_good()
    {
        string file;
        long size;
        using (var first = BrowserLoader.Place(_root)) { file = first.Name; size = first.Length; }
        Assert.Equal(BrowserLoader.FileName, Path.GetFileName(file));
        Assert.True(size > 50_000);
        byte[] right = File.ReadAllBytes(file);
        Assert.Equal("MZ"u8.ToArray(), right[..2]);

        File.Delete(file);
        BrowserLoader.Place(_root).Dispose();
        Assert.Equal(right, File.ReadAllBytes(file));

        byte[] wrong = [.. right];
        wrong[^1] ^= 1;
        File.WriteAllBytes(file, wrong);
        BrowserLoader.Place(_root).Dispose();
        Assert.Equal(right, File.ReadAllBytes(file));

        File.WriteAllText(file, "x");
        BrowserLoader.Place(_root).Dispose();
        Assert.Equal(right, File.ReadAllBytes(file));
        Assert.Single(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void While_it_is_held_nobody_deletes_it_and_a_second_copy_of_the_program_reads_it_too()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var one = BrowserLoader.Place(_root);
        using var two = BrowserLoader.Place(_root);
        Assert.Equal(one.Name, two.Name);
        Assert.ThrowsAny<Exception>(() => File.Delete(one.Name));
        Assert.True(File.Exists(one.Name));
    }
}
