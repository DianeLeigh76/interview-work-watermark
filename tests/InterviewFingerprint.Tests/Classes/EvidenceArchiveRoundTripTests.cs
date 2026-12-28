using InterviewFingerprint.Classes;
using Xunit;

namespace InterviewFingerprint.Tests.Classes;

public sealed class EvidenceArchiveRoundTripTests : IProgress<Int32>
{
    private Action<Int32>? progressCallback;

    void IProgress<Int32>.Report(Int32 completed)
    {
        progressCallback?.Invoke(completed);
    }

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

            var initial = EvidenceArchive.VerifyWithResult(root, manifestPath, archive.Sha256);
            Assert.True(initial.AllFilesMatch);
            Assert.True(initial.SuppliedDigestMatched);
            var withoutDigest = EvidenceArchive.VerifyWithResult(root, manifestPath);
            Assert.True(withoutDigest.AllFilesMatch);
            Assert.False(withoutDigest.SuppliedDigestMatched);
            Assert.Equal(3, initial.Matching.Length);
            Assert.Empty(initial.Changed);
            Assert.Empty(initial.Missing);
            Assert.Empty(initial.Unexpected);

            File.WriteAllText(Path.Combine(root, "changed.txt"), "after!");
            File.Delete(Path.Combine(root, "missing.txt"));
            File.WriteAllText(Path.Combine(root, "unexpected.txt"), "new");

            var result = EvidenceArchive.VerifyWithResult(root, manifestPath, archive.Sha256);
            Assert.False(result.AllFilesMatch);
            Assert.True(result.SuppliedDigestMatched);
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

    [Fact]
    public void VerifyRejectsIncorrectDigestAndHonorsCancellation()
    {
        String workspace = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        String root = Path.Combine(workspace, "evidence");
        String manifestPath = Path.Combine(workspace, "manifest.json");
        String cancelledPath = Path.Combine(workspace, "cancelled.json");
        Directory.CreateDirectory(root);
        try
        {
            String evidencePath = Path.Combine(root, "sample.txt");
            File.WriteAllText(evidencePath, "synthetic evidence");
            var archive = EvidenceArchive.Create(root, manifestPath, "synthetic-test");
            Byte[] originalManifest = File.ReadAllBytes(manifestPath);
            String wrongDigest = (archive.Sha256[0] == '0' ? "1" : "0") + archive.Sha256[1..];

            Assert.Throws<InvalidDataException>(() =>
                EvidenceArchive.Verify(root, manifestPath, wrongDigest));

            using CancellationTokenSource cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                EvidenceArchive.Verify(root, manifestPath, archive.Sha256, cancellation.Token));
            Assert.ThrowsAny<OperationCanceledException>(() =>
                EvidenceArchive.Create(root, cancelledPath, "cancelled-test", cancellation.Token));

            Assert.False(File.Exists(cancelledPath));
            Assert.Equal(originalManifest, File.ReadAllBytes(manifestPath));
            Assert.Equal("synthetic evidence", File.ReadAllText(evidencePath));
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public void VerifyRejectsManifestChangedAfterCreation()
    {
        String workspace = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        String root = Path.Combine(workspace, "evidence");
        String manifestPath = Path.Combine(workspace, "manifest.json");
        Directory.CreateDirectory(root);
        try
        {
            String evidencePath = Path.Combine(root, "sample.txt");
            File.WriteAllText(evidencePath, "original");
            var archive = EvidenceArchive.Create(root, manifestPath, "digest-test");
            File.AppendAllText(manifestPath, " ");
            Byte[] modifiedManifest = File.ReadAllBytes(manifestPath);

            Assert.Throws<InvalidDataException>(() =>
                EvidenceArchive.Verify(root, manifestPath, archive.Sha256));

            var result = EvidenceArchive.Verify(root, manifestPath);
            Assert.Equal(new String[] { "sample.txt" }, result.Matching);
            Assert.Equal(modifiedManifest, File.ReadAllBytes(manifestPath));
            Assert.Equal("original", File.ReadAllText(evidencePath));
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public void VerifyRejectsCaseCollidingManifestPaths()
    {
        String workspace = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        String root = Path.Combine(workspace, "evidence");
        String manifestPath = Path.Combine(workspace, "manifest.json");
        Directory.CreateDirectory(root);
        try
        {
            String evidencePath = Path.Combine(root, "sample.txt");
            File.WriteAllText(evidencePath, "original");
            EvidenceArchive.Create(root, manifestPath, "collision-test");
            String original = File.ReadAllText(manifestPath);
            var document = System.Text.Json.Nodes.JsonNode.Parse(original)!;
            var files = document["Files"]!.AsArray();
            var duplicate = files[0]!.DeepClone();
            duplicate["Path"] = "SAMPLE.txt";
            files.Add(duplicate);
            File.WriteAllText(manifestPath, document.ToJsonString());
            Byte[] modified = File.ReadAllBytes(manifestPath);

            Assert.Throws<InvalidDataException>(() =>
                EvidenceArchive.Verify(root, manifestPath));
            Assert.Equal(modified, File.ReadAllBytes(manifestPath));
            Assert.Equal("original", File.ReadAllText(evidencePath));
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public void CreateRejectsOutputInsideEvidenceDirectory()
    {
        String root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            String evidencePath = Path.Combine(root, "sample.txt");
            String outputPath = Path.Combine(root, "new-folder", "manifest.json");
            File.WriteAllText(evidencePath, "original");

            Assert.Throws<ArgumentException>(() =>
                EvidenceArchive.Create(root, outputPath, "destination-test"));

            Assert.False(Directory.Exists(Path.GetDirectoryName(outputPath)!));
            Assert.Equal("original", File.ReadAllText(evidencePath));
            Assert.Single(Directory.GetFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CreateCancelsAfterFirstRecordedFileWithoutPublishingManifest()
    {
        String workspace = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        String root = Path.Combine(workspace, "evidence");
        String manifestPath = Path.Combine(workspace, "manifest.json");
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "first.txt"), "first");
            File.WriteAllText(Path.Combine(root, "second.txt"), "second");
            using CancellationTokenSource cancellation = new CancellationTokenSource();
            Int32 reported = 0;
            progressCallback = completed =>
            {
                reported = completed;
                cancellation.Cancel();
            };

            Assert.ThrowsAny<OperationCanceledException>(() =>
                EvidenceArchive.Create(root, manifestPath, "active-cancellation", cancellation.Token, this));

            Assert.Equal(1, reported);
            Assert.False(File.Exists(manifestPath));
            Assert.Single(Directory.GetFileSystemEntries(workspace));
            Assert.Equal("first", File.ReadAllText(Path.Combine(root, "first.txt")));
            Assert.Equal("second", File.ReadAllText(Path.Combine(root, "second.txt")));
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public void VerifyCancelsAfterFirstEntryWithoutChangingEvidence()
    {
        String workspace = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        String root = Path.Combine(workspace, "evidence");
        String manifestPath = Path.Combine(workspace, "manifest.json");
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "first.txt"), "first");
            File.WriteAllText(Path.Combine(root, "second.txt"), "second");
            var archive = EvidenceArchive.Create(root, manifestPath, "verify-cancellation");
            Byte[] originalManifest = File.ReadAllBytes(manifestPath);
            using CancellationTokenSource cancellation = new CancellationTokenSource();
            Int32 reported = 0;
            progressCallback = completed =>
            {
                reported = completed;
                cancellation.Cancel();
            };

            Assert.ThrowsAny<OperationCanceledException>(() =>
                EvidenceArchive.Verify(root, manifestPath, archive.Sha256, cancellation.Token, this));

            Assert.Equal(1, reported);
            Assert.Equal(originalManifest, File.ReadAllBytes(manifestPath));
            Assert.Equal("first", File.ReadAllText(Path.Combine(root, "first.txt")));
            Assert.Equal("second", File.ReadAllText(Path.Combine(root, "second.txt")));
            Assert.Equal(2, Directory.GetFileSystemEntries(root).Length);
            Assert.Equal(2, Directory.GetFileSystemEntries(workspace).Length);
        }
        finally
        {
            progressCallback = null;
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public void CreateRejectsFilesAddedDuringProgressWithoutPublishingManifest()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String root = Path.Combine(workspace.Root, "evidence");
        String manifestPath = Path.Combine(workspace.Root, "manifest.json");
        Directory.CreateDirectory(root);
        String originalPath = Path.Combine(root, "original.txt");
        String addedPath = Path.Combine(root, "added.txt");
        File.WriteAllText(originalPath, "original");
        List<Int32> reported = new List<Int32>();
        progressCallback = completed =>
        {
            reported.Add(completed);
            File.WriteAllText(addedPath, "new");
        };

        InvalidDataException problem = Assert.Throws<InvalidDataException>(() =>
            EvidenceArchive.CreateWithResult(root, manifestPath, "inventory-change",
                CancellationToken.None, this));

        Assert.Contains("file list changed during archive creation", problem.Message);
        Assert.Equal(new Int32[] { 1 }, reported.ToArray());
        Assert.False(File.Exists(manifestPath));
        Assert.Single(Directory.GetFileSystemEntries(workspace.Root));
        Assert.Equal("original", File.ReadAllText(originalPath));
        Assert.Equal("new", File.ReadAllText(addedPath));
    }

    [Fact]
    public void VerifyRejectsFilesAddedDuringProgressWithoutChangingManifest()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String root = Path.Combine(workspace.Root, "evidence");
        String manifestPath = Path.Combine(workspace.Root, "manifest.json");
        Directory.CreateDirectory(root);
        String originalPath = Path.Combine(root, "original.txt");
        String addedPath = Path.Combine(root, "added.txt");
        File.WriteAllText(originalPath, "original");
        var archive = EvidenceArchive.CreateWithResult(root, manifestPath, "inventory-change");
        Byte[] originalManifest = File.ReadAllBytes(manifestPath);
        List<Int32> reported = new List<Int32>();
        progressCallback = completed =>
        {
            reported.Add(completed);
            File.WriteAllText(addedPath, "new");
        };

        InvalidDataException problem = Assert.Throws<InvalidDataException>(() =>
            EvidenceArchive.VerifyWithResult(root, manifestPath, archive.Sha256,
                CancellationToken.None, this));

        Assert.Contains("file list changed during verification", problem.Message);
        Assert.Equal(new Int32[] { 1 }, reported.ToArray());
        Assert.Equal(originalManifest, File.ReadAllBytes(manifestPath));
        Assert.Equal("original", File.ReadAllText(originalPath));
        Assert.Equal("new", File.ReadAllText(addedPath));
    }

    [Fact]
    public void VerifyReportsProgressForMissingAndChangedEntries()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String root = Path.Combine(workspace.Root, "evidence");
        String manifestPath = Path.Combine(workspace.Root, "manifest.json");
        Directory.CreateDirectory(root);
        String changedPath = Path.Combine(root, "changed.txt");
        String missingPath = Path.Combine(root, "missing.txt");
        File.WriteAllText(Path.Combine(root, "matching.txt"), "original");
        File.WriteAllText(changedPath, "before");
        File.WriteAllText(missingPath, "removed");
        var archive = EvidenceArchive.CreateWithResult(root, manifestPath, "progress-count");
        File.WriteAllText(changedPath, "after");
        File.Delete(missingPath);

        List<Int32> reported = new List<Int32>();
        progressCallback = reported.Add;
        var result = EvidenceArchive.VerifyWithResult(root, manifestPath, archive.Sha256,
            CancellationToken.None, this);

        Assert.Equal(new Int32[] { 1, 2, 3 }, reported.ToArray());
        Assert.Equal(new String[] { "matching.txt" }, result.Matching);
        Assert.Equal(new String[] { "changed.txt" }, result.Changed);
        Assert.Equal(new String[] { "missing.txt" }, result.Missing);
        Assert.Empty(result.Unexpected);
    }

    [Fact]
    public void VerifyRejectsOversizedManifestBeforeParsing()
    {
        String workspace = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        String root = Path.Combine(workspace, "evidence");
        String manifestPath = Path.Combine(workspace, "manifest.json");
        Directory.CreateDirectory(root);
        try
        {
            String evidencePath = Path.Combine(root, "sample.txt");
            File.WriteAllText(evidencePath, "original");
            Int64 oversizedLength = 64L * 1024 * 1024 + 1;
            using (FileStream stream = File.Create(manifestPath))
            {
                stream.SetLength(oversizedLength);
            }

            InvalidDataException problem = Assert.Throws<InvalidDataException>(() =>
                EvidenceArchive.Verify(root, manifestPath));

            Assert.Contains("64 MiB", problem.Message);
            Assert.Equal(oversizedLength, new FileInfo(manifestPath).Length);
            Assert.Equal("original", File.ReadAllText(evidencePath));
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Theory]
    [InlineData("SchemaVersion")]
    [InlineData("SubmissionId")]
    [InlineData("RecordedUtc")]
    [InlineData("Files")]
    [InlineData("Path")]
    [InlineData("Sha256")]
    [InlineData("Bytes")]
    public void InspectRejectsMissingRequiredMetadata(String property)
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String root = Path.Combine(workspace.Root, "evidence");
        String manifestPath = Path.Combine(workspace.Root, "manifest.json");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "empty.txt"), Array.Empty<Byte>());
        EvidenceArchive.Create(root, manifestPath, "required-metadata");
        var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        var target = property is "Path" or "Sha256" or "Bytes"
            ? document["Files"]![0]!.AsObject()
            : document;
        Assert.True(target.Remove(property));
        File.WriteAllText(manifestPath, document.ToJsonString());

        InvalidDataException problem = Assert.Throws<InvalidDataException>(() =>
            EvidenceArchive.InspectManifest(manifestPath));

        Assert.Contains("missing required metadata", problem.Message);
    }

    [Fact]
    public void InspectAcceptsZeroByteEntryWithoutOriginalEvidence()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String root = Path.Combine(workspace.Root, "evidence");
        String manifestPath = Path.Combine(workspace.Root, "manifest.json");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "empty.txt"), Array.Empty<Byte>());
        var archive = EvidenceArchive.Create(root, manifestPath, "offline-inspection");
        Directory.Delete(root, true);

        var manifest = EvidenceArchive.InspectManifest(manifestPath, archive.Sha256);

        Assert.Equal("offline-inspection", manifest.SubmissionId);
        var entry = Assert.Single(manifest.Files);
        Assert.Equal("empty.txt", entry.Path);
        Assert.Equal(0L, entry.Bytes);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Array.Empty<Byte>())),
            entry.Sha256.ToUpperInvariant());
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void InspectWrapsMalformedJsonInActionableError()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String manifestPath = Path.Combine(workspace.Root, "manifest.json");
        File.WriteAllText(manifestPath, "{");

        InvalidDataException problem = Assert.Throws<InvalidDataException>(() =>
            EvidenceArchive.InspectManifest(manifestPath));

        Assert.Contains("not valid JSON", problem.Message);
        Assert.IsType<System.Text.Json.JsonException>(problem.InnerException);
    }
}
