using Microsoft.VisualStudio.TestTools.UnitTesting;
using Spork.Steps.Implementations;
using System;
using System.IO;

namespace Spork.Test
{
    [TestClass]
    public class PackageInstallStepTests
    {
        [TestMethod]
        [DataRow("https://example.test/installer.msi?download=1", ".msi")]
        [DataRow("https://example.test/installer.exe", ".exe")]
        [DataRow("https://example.test/installer.vbs?download=1", ".vbs")]
        [DataRow("https://example.test/installer.zip", ".exe")]
        public void GetFileExtensionFromUrl_ReturnsExpectedExtension(string url, string expected)
        {
            Assert.AreEqual(expected, PackageInstallStep.GetFileExtensionFromUrl(url));
        }

        [TestMethod]
        public void CreateProcessStartInfo_RunsVbsThroughWindowsScriptHost()
        {
            var filePath = @"C:\Program Files\installer.vbs";

            var startInfo = PackageInstallStep.CreateProcessStartInfo(filePath, "/quiet");

            Assert.AreEqual(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wscript.exe"),
                startInfo.FileName);
            Assert.AreEqual("\"C:\\Program Files\\installer.vbs\" /quiet", startInfo.Arguments);
            Assert.IsFalse(startInfo.UseShellExecute);
        }
    }
}
