using System;
using System.IO;
using Gloam.Core.Calibration;
using Xunit;

namespace Gloam.Tests
{
    public sealed class ArgyllPathFinderTests
    {
        [Fact]
        public void IsValidArgyllBinPath_RequiresSpotreadAndDispwin()
        {
            string dir = CreateTempDirectory();
            try
            {
                File.WriteAllText(Path.Combine(dir, "spotread.exe"), "");

                Assert.False(ArgyllPathFinder.IsValidArgyllBinPath(dir));

                File.WriteAllText(Path.Combine(dir, "dispwin.exe"), "");

                Assert.True(ArgyllPathFinder.IsValidArgyllBinPath(dir));
            }
            finally
            {
                DeleteDirectory(dir);
            }
        }

        [Fact]
        public void SearchWingetArgyll_FindsArgyllPackageBinFolders_Only()
        {
            string root = CreateTempDirectory();
            try
            {
                string bin = Path.Combine(root, "GraemeGill.ArgyllCMS_Microsoft.Winget.Source_8wekyb3d8bbwe", "Argyll_V3.5.0", "bin");
                Directory.CreateDirectory(bin);
                Directory.CreateDirectory(Path.Combine(root, "Other.Package_x", "Argyll_V3.5.0", "bin"));

                Assert.Equal(new[] { bin }, ArgyllPathFinder.SearchWingetArgyll(root));
                Assert.Empty(ArgyllPathFinder.SearchWingetArgyll(Path.Combine(root, "missing")));
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Theory]
        [InlineData(@"..\dispwin.exe")]
        [InlineData(@"bin\dispwin.exe")]
        [InlineData(@"C:\Argyll\bin\dispwin.exe")]
        public void FindArgyllToolPath_RejectsPathArguments(string executableName)
        {
            Assert.Throws<ArgumentException>(() => ArgyllPathFinder.FindArgyllToolPath(executableName));
        }

        private static string CreateTempDirectory()
        {
            string dir = Path.Combine(Path.GetTempPath(), "GloamArgyllPathFinderTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DeleteDirectory(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup for test temp files.
            }
        }
    }
}
