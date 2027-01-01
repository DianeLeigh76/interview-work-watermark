using System.Text.Json;
using InterviewFingerprint.Tests.Records;
using Xunit;

namespace InterviewFingerprint.Tests.Classes;

public sealed class SubmissionCliTests
{
    [Fact]
    public async Task SubmissionPersistsAcrossSeparateProcesses()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        String folder = Path.Combine(workspace.Root, "submissions");
        CliResult empty = await CliRunner.RunAsync(null, "submission-list", "--directory", folder);
        Assert.Equal(0, empty.ExitCode);
        using JsonDocument emptyList = JsonDocument.Parse(empty.Output);
        Assert.Equal(0, emptyList.RootElement.GetArrayLength());
        Assert.False(Directory.Exists(folder));

        CliResult created = await CliRunner.RunAsync(null, "submission-create",
            "--directory", folder, "--title", "Example assignment", "--employer", "Example employer");
        Assert.Equal(0, created.ExitCode);
        using JsonDocument record = JsonDocument.Parse(created.Output);
        String identifier = record.RootElement.GetProperty("Id").GetString()!;
        Assert.True(Guid.TryParseExact(identifier, "N", out Guid parsed));
        Assert.NotEqual(Guid.Empty, parsed);
        Assert.Equal("Example assignment", record.RootElement.GetProperty("Title").GetString());
        Assert.Equal("Example employer", record.RootElement.GetProperty("Employer").GetString());

        CliResult shown = await CliRunner.RunAsync(null, "submission-show",
            "--directory", folder, "--id", identifier);
        Assert.Equal(0, shown.ExitCode);
        Assert.Equal(created.Output.Trim(), shown.Output.Trim());

        CliResult listed = await CliRunner.RunAsync(null, "submission-list", "--directory", folder);
        Assert.Equal(0, listed.ExitCode);
        using JsonDocument list = JsonDocument.Parse(listed.Output);
        Assert.Equal(1, list.RootElement.GetArrayLength());
        Assert.Equal(identifier, list.RootElement[0].GetProperty("Id").GetString());
    }

    [Fact]
    public async Task InvalidSubmissionCommandsPreserveExistingRecord()
    {
        using TemporaryDirectory workspace = new TemporaryDirectory();
        CliResult created = await CliRunner.RunAsync(null, "submission-create",
            "--directory", workspace.Root, "--title", "Original assignment");
        Assert.Equal(0, created.ExitCode);
        String path = Assert.Single(Directory.GetFiles(workspace.Root));
        Byte[] original = File.ReadAllBytes(path);

        CliResult invalid = await CliRunner.RunAsync(null, "submission-show",
            "--directory", workspace.Root, "--id", "../outside");
        Assert.Equal(2, invalid.ExitCode);

        CliResult missingTitle = await CliRunner.RunAsync(null, "submission-create",
            "--directory", workspace.Root);
        Assert.Equal(2, missingTitle.ExitCode);
        Assert.Equal(path, Assert.Single(Directory.GetFiles(workspace.Root)));
        Assert.Equal(original, File.ReadAllBytes(path));
    }
}
