using InterviewFingerprint.Classes;
using Xunit;

namespace InterviewFingerprint.Tests.Classes;

public sealed class EvidenceArchiveRoundTripTests
{
    [Fact]
    public void VerifyClassifiesEvidenceWithoutModifyingOriginals()
    {
        String workspace = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        String root = Path.Combine(workspace, "evidence");
        String manifestPath = Path.Combine(workspace, "manifest.json");
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "matching.txt"), "original");
            File.WriteAllText(Path.Combine(root, "changed.txt"), "before");
            File.WriteAllText(Path.Combine(root, "missing.txt"), "removed");
            var archive = EvidenceArchive.Create(root, manifestPath, "synthetic-test");
            Byte[] manifestBytes = File.ReadAllBytes(manifestPath);

            var initial = EvidenceArchive.Verify(root, manifestPath, archive.Sha256);
            Assert.Equal(3, initial.Matching.Length);
            Assert.Empty(initial.Changed);
            Assert.Empty(initial.Missing);
            Assert.Empty(initial.Unexpected);

            File.WriteAllText(Path.Combine(root, "changed.txt"), "after!");
            File.Delete(Path.Combine(root, "missing.txt"));
            File.WriteAllText(Path.Combine(root, "unexpected.txt"), "new");

            var result = EvidenceArchive.Verify(root, manifestPath, archive.Sha256);
            Assert.Equal(new String[] { "matching.txt" }, result.Matching);
            Assert.Equal(new String[] { "changed.txt" }, result.Changed);
            Assert.Equal(new String[] { "missing.txt" }, result.Missing);
            Assert.Equal(new String[] { "unexpected.txt" }, result.Unexpected);
            Assert.Equal("original", File.ReadAllText(Path.Combine(root, "matching.txt")));
            Assert.Equal("after!", File.ReadAllText(Path.Combine(root, "changed.txt")));
            Assert.Equal("new", File.ReadAllText(Path.Combine(root, "unexpected.txt")));
            Assert.False(File.Exists(Path.Combine(root, "missing.txt")));
            Assert.Equal(manifestBytes, File.ReadAllBytes(manifestPath));

            Assert.Throws<IOException>(() => EvidenceArchive.Create(root, manifestPath, "replacement"));
            Assert.Equal(manifestBytes, File.ReadAllBytes(manifestPath));
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }
}
