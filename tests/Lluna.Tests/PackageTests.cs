#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;

namespace Lluna.Tests
{
    /// <summary>Keeps the Unity package (src/Lluna) importable: Unity ignores files without a .meta in a git package.</summary>
    public sealed class PackageTests
    {
        private static readonly string PackageDir = Path.Combine(RepoRoot(), "src", "Lluna");

        [Test]
        public void VersionMatchesPackageJson()
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(PackageDir, "package.json")));
            Assert.AreEqual(LlunaInfo.Version, json.RootElement.GetProperty("version").GetString());
            Assert.AreEqual("com.nightterror.lluna", json.RootElement.GetProperty("name").GetString());
        }

        [Test]
        public void AssemblyHasNoEngineReferences()
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(PackageDir, "Lluna.asmdef")));
            Assert.IsTrue(json.RootElement.GetProperty("noEngineReferences").GetBoolean());
            Assert.AreEqual(0, json.RootElement.GetProperty("references").GetArrayLength());
        }

        [Test]
        public void EveryFileAndFolderHasAMetaAndNoMetaIsOrphaned()
        {
            var entries = Directory.EnumerateFileSystemEntries(PackageDir, "*", SearchOption.AllDirectories).ToList();
            var missing = entries.Where(p => !p.EndsWith(".meta", StringComparison.Ordinal) && !entries.Contains(p + ".meta")).ToList();
            var orphans = entries.Where(p => p.EndsWith(".meta", StringComparison.Ordinal) && !entries.Contains(p.Substring(0, p.Length - 5))).ToList();
            CollectionAssert.IsEmpty(missing, "files without .meta (Unity ignores them in a git package)");
            CollectionAssert.IsEmpty(orphans, ".meta files without their asset");
        }

        [Test]
        public void MetaGuidsAreUnique()
        {
            var guids = Directory.EnumerateFiles(PackageDir, "*.meta", SearchOption.AllDirectories)
                .Select(p => File.ReadLines(p).First(l => l.StartsWith("guid: ", StringComparison.Ordinal)).Substring(6))
                .ToList();
            Assert.AreEqual(guids.Count, guids.Distinct().Count());
        }

        private static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Lluna.sln")))
                    return dir.FullName;
            throw new DirectoryNotFoundException("Lluna.sln not found above the test directory.");
        }
    }
}
