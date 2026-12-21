using System.IO;
using NUnit.Framework;

namespace Lluna.Tests
{
    internal static class RepoPaths
    {
        /// <summary>Repository root (the folder that holds Lluna.sln).</summary>
        public static string Root
        {
            get
            {
                var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
                while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Lluna.sln")))
                    dir = dir.Parent;
                Assert.That(dir, Is.Not.Null, "Lluna.sln not found above the test directory.");
                return dir!.FullName;
            }
        }
    }
}
