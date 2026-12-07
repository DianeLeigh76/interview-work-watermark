using System.Text.Json;
using InterviewFingerprint.Records;

namespace InterviewFingerprint.Classes;

/// <summary>Creates a portable evidence manifest without modifying source files.</summary>
public static class EvidenceArchive
{
    private const Int64 MaxManifestBytes = 64L * 1024 * 1024;

    public static (Manifest Manifest, String Sha256) Create(
        String input, String output, String submissionId,
        CancellationToken cancellationToken = default,
        IProgress<Int32>? completedFiles = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(output);
        ArgumentException.ThrowIfNullOrWhiteSpace(submissionId);
        String root = Path.GetFullPath(input);
        String destination = Path.GetFullPath(output);
        ValidateDestination(root, destination);
        IReadOnlyList<String> inventory = EvidenceFiles.Enumerate(root, cancellationToken);
        if (inventory.Count == 0)
        {
            throw new InvalidDataException("Cannot archive an empty evidence directory.");
        }

        FileRecord[] records = CollectRecords(root, inventory, cancellationToken, completedFiles);
        IReadOnlyList<String> finalInventory = EvidenceFiles.Enumerate(root, cancellationToken);
        if (!inventory.SequenceEqual(finalInventory, StringComparer.Ordinal))
        {
            throw new InvalidDataException("Evidence file list changed during archive creation.");
        }

        Manifest manifest = new Manifest(1, submissionId, DateTimeOffset.UtcNow, records);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        ValidateDestination(root, destination);
        JsonSerializerOptions options = new JsonSerializerOptions
        {
            WriteIndented = true
        };
        String digest = EvidenceOutput.WriteNewFileAtomically(destination,
            stream => JsonSerializer.Serialize(stream, manifest, options),
            MaxManifestBytes, null, cancellationToken);
        return (manifest, digest);
    }

    private static FileRecord[] CollectRecords(String root, IReadOnlyList<String> inventory,
        CancellationToken cancellationToken, IProgress<Int32>? completedFiles)
    {
        List<FileRecord> records = new List<FileRecord>(inventory.Count);
        foreach (String file in inventory)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (String Sha256, Int64 Bytes) snapshot = EvidenceOutput.HashFileAndLength(file, cancellationToken);
            records.Add(new FileRecord(EvidenceFiles.ToManifestPath(root, file),
                snapshot.Sha256, snapshot.Bytes));
            completedFiles?.Report(records.Count);
        }

        return records.ToArray();
    }

    private static void ValidateDestination(String root, String destination)
    {
        String relative = Path.GetRelativePath(root, destination);
        if (relative == "." || (relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !Path.IsPathRooted(relative)))
        {
            throw new ArgumentException("Output must be outside the source directory.");
        }

        EvidenceFiles.RejectLinkedAncestors(destination);
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            throw new IOException("The output already exists. Choose a different output filename.");
        }
    }
}
