using Matrishka.Core;
using Xunit;

namespace Matrishka.Tests;

public class FileNamingTests
{
    [Fact]
    public void RandomToken_is_three_alphanumeric_chars()
    {
        for (int i = 0; i < 50; i++)
        {
            string t = FileNaming.RandomToken();
            Assert.Equal(3, t.Length);
            Assert.All(t, c => Assert.True(char.IsLetterOrDigit(c) && c < 128));
        }
    }

    [Fact]
    public void UniqueRecoveredPath_uses_recovered_prefix_and_three_chars()
    {
        string tmp = Directory.CreateTempSubdirectory("matrishka-fnaming-").FullName;
        try
        {
            string p = FileNaming.UniqueRecoveredPath(tmp, "movie", ".mp4");
            string name = Path.GetFileName(p);
            Assert.StartsWith("recovered_", name);
            Assert.EndsWith("_movie.mp4", name);
            // recovered_XXX_movie.mp4 → token between the two underscores
            int firstUnderscore = "recovered_".Length;
            string token = name.Substring(firstUnderscore, 3);
            Assert.All(token, c => Assert.True(char.IsLetterOrDigit(c)));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public void UniqueRecoveredPath_skips_existing_files()
    {
        string tmp = Directory.CreateTempSubdirectory("matrishka-fnaming-").FullName;
        try
        {
            // Pre-create 200 of the 238 328 possible "recovered_*_x.mp4" filenames — vanishingly
            // unlikely to collide, but if it does the helper must regenerate.
            for (int i = 0; i < 200; i++)
            {
                string forced = FileNaming.UniqueRecoveredPath(tmp, "x", ".mp4");
                File.WriteAllText(forced, "");
            }
            string fresh = FileNaming.UniqueRecoveredPath(tmp, "x", ".mp4");
            Assert.False(File.Exists(fresh));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public void UniqueEncodedPath_uses_Encoded_prefix()
    {
        string tmp = Directory.CreateTempSubdirectory("matrishka-fnaming-").FullName;
        try
        {
            string p = FileNaming.UniqueEncodedPath(tmp, "cover", ".mp4");
            string name = Path.GetFileName(p);
            Assert.StartsWith("Encoded_", name);
            Assert.EndsWith("_cover.mp4", name);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Theory]
    [InlineData("Encoded_{xyz}_{FileName}{ext}", "movie", ".mp4", "Aa1", "Encoded_Aa1_movie.mp4")]
    [InlineData("{FileName}__{xyz}{ext}",        "clip",  ".mov", "Bb2", "clip__Bb2.mov")]
    [InlineData("{xyz}-{FileName}",               "x",     "",     "Cc3", "Cc3-x")]
    [InlineData("recovered_{xyz}_{FileName}{ext}", "data", ".bin", "Dd4", "recovered_Dd4_data.bin")]
    public void Expand_replaces_all_merge_fields(string pattern, string baseName, string ext, string xyz, string expected)
    {
        Assert.Equal(expected, FileNaming.Expand(pattern, baseName, ext, xyz));
    }

    [Fact]
    public void UniquePathFromPattern_uses_custom_template()
    {
        string tmp = Directory.CreateTempSubdirectory("matrishka-fnaming-").FullName;
        try
        {
            string p = FileNaming.UniquePathFromPattern(tmp, "Custom-{FileName}__{xyz}{ext}", "video", ".mkv");
            string name = Path.GetFileName(p);
            Assert.StartsWith("Custom-video__", name);
            Assert.EndsWith(".mkv", name);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public void UniquePathFromPattern_throws_when_no_xyz_and_collision()
    {
        string tmp = Directory.CreateTempSubdirectory("matrishka-fnaming-").FullName;
        try
        {
            string path = Path.Combine(tmp, "fixed.bin");
            File.WriteAllText(path, "");
            Assert.Throws<IOException>(() =>
                FileNaming.UniquePathFromPattern(tmp, "fixed{ext}", "ignored", ".bin"));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }
}
