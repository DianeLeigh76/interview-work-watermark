using InterviewFingerprint.Classes;
using InterviewFingerprint.Records;
using Xunit;

namespace InterviewFingerprint.Tests.Classes;

public sealed class SubmissionStoreTests
{
    [Fact]
    public void CreatesAndListsPersistentSubmissions()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String folder = Path.Combine(workspace.Root, "submissions");
        SubmissionStore store = new SubmissionStore(folder);
        Assert.Empty(store.List());
        Assert.False(Directory.Exists(folder));

        SubmissionRecord first = store.Create("  Example assignment  ", " Example employer ");
        SubmissionRecord second = store.Create("Another assignment");
        Assert.True(SubmissionIdentifiers.IsGeneratedIdentifier(first.Id));
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("Example assignment", first.Title);
        Assert.Equal("Example employer", first.Employer);

        SubmissionStore reopened = new SubmissionStore(folder);
        Assert.Equal(first, reopened.Load(first.Id));
        Assert.Equal(second, reopened.Load(second.Id));
        Assert.Null(second.Employer);
        Assert.Equal(2, reopened.List().Count);
        Assert.Contains(first, reopened.List());
        Assert.Contains(second, reopened.List());
    }

    [Fact]
    public void SaveNewRefusesToOverwriteExistingRecord()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        SubmissionStore store = new SubmissionStore(workspace.Root);
        SubmissionRecord record = store.Create("Original title");
        String path = Path.Combine(workspace.Root, record.Id + ".json");
        Byte[] original = File.ReadAllBytes(path);

        Assert.Throws<IOException>(() => store.SaveNew(record with
        {
            Title = "Replacement title"
        }));

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(record, store.Load(record.Id));
        Assert.Single(Directory.GetFileSystemEntries(workspace.Root));
    }

    [Fact]
    public void RejectsMismatchedRecordAndUnsafeIdentifier()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        SubmissionStore store = new SubmissionStore(workspace.Root);
        SubmissionRecord record = store.Create("Example assignment");
        String otherId = SubmissionIdentifiers.Create();
        File.Copy(Path.Combine(workspace.Root, record.Id + ".json"),
            Path.Combine(workspace.Root, otherId + ".json"));

        Assert.Throws<InvalidDataException>(() => store.Load(otherId));
        Assert.Throws<ArgumentException>(() => store.Load("../outside"));
        Assert.Throws<InvalidDataException>(() => store.List());
        Assert.Equal(record, store.Load(record.Id));
    }

    [Fact]
    public void CancelledCreationDoesNotCreateStorage()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String folder = Path.Combine(workspace.Root, "submissions");
        SubmissionStore store = new SubmissionStore(folder);
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            store.Create("Example assignment", cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(folder));
    }
}
