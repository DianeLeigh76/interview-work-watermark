using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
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

        ValidateCollectedRecords(root, records, cancellationToken);
        IReadOnlyList<String> verifiedInventory = EvidenceFiles.Enumerate(root, cancellationToken);
        if (!inventory.SequenceEqual(verifiedInventory, StringComparer.Ordinal))
        {
            throw new InvalidDataException("Evidence file list changed during archive creation.");
        }

        ValidatePortableManifestTree(records.Select(record => record.Path), cancellationToken);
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
            MaxManifestBytes, temporary => ValidateGeneratedManifest(temporary, manifest, cancellationToken),
            cancellationToken);
        return (manifest, digest);
    }

    /// <summary>Creates a manifest and returns a named result for application workflows.</summary>
    public static ArchiveCreationResult CreateWithResult(
        String input, String output, String submissionId,
        CancellationToken cancellationToken = default,
        IProgress<Int32>? completedFiles = null)
    {
        (Manifest Manifest, String Sha256) result = Create(input, output, submissionId,
            cancellationToken, completedFiles);
        return new ArchiveCreationResult(result.Manifest, result.Sha256);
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

    private static void ValidateCollectedRecords(String root, FileRecord[] records,
        CancellationToken cancellationToken)
    {
        foreach (FileRecord record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            String file = EvidenceFiles.Resolve(root, record.Path);
            (String Sha256, Int64 Bytes) snapshot = EvidenceOutput.HashFileAndLength(file, cancellationToken);
            if (snapshot.Bytes != record.Bytes ||
                !String.Equals(snapshot.Sha256, record.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Evidence file contents changed during archive creation: " + record.Path);
            }
        }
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

    /// <summary>Checks evidence against a manifest without modifying either.</summary>
    public static (Manifest Manifest, String[] Matching, String[] Changed, String[] Missing, String[] Unexpected) Verify(
        String input, String manifestFile, String? expectedDigest = null,
        CancellationToken cancellationToken = default)
    {
        return Verify(input, manifestFile, expectedDigest, cancellationToken, null);
    }

    public static (Manifest Manifest, String[] Matching, String[] Changed, String[] Missing, String[] Unexpected) Verify(
        String input, String manifestFile, String? expectedDigest,
        CancellationToken cancellationToken, IProgress<Int32>? completedFiles)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestFile);
        if (expectedDigest is not null && (expectedDigest.Length != 64 || !expectedDigest.All(Uri.IsHexDigit)))
        {
            throw new ArgumentException("Expected SHA-256 must be exactly 64 hexadecimal characters.");
        }

        String root = Path.GetFullPath(input);
        EvidenceFiles.RejectLinkedAncestors(root);
        Manifest manifest = InspectManifest(manifestFile, expectedDigest, cancellationToken);
        StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<String> expected = new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        List<(String File, String Relative, FileRecord Record)> validated = new();
        ValidateManifestEntries(root, manifest.Files, expected, validated, cancellationToken);
        ValidatePortableManifestTree(validated.Select(item => item.Relative), cancellationToken);
        String[] actual = EvidenceFiles.Enumerate(root, cancellationToken)
            .Select(file => EvidenceFiles.ToManifestPath(root, file)).ToArray();
        HashSet<String> actualPaths = new HashSet<String>(actual, comparer);
        List<String> matching = new();
        List<String> changed = new();
        List<String> missing = new();
        Int32 completed = 0;
        foreach (var item in validated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EvidenceFiles.RejectLinkedAncestors(item.File);
            if (!actualPaths.Contains(item.Relative) || !File.Exists(item.File))
            {
                missing.Add(item.Relative);
                completedFiles?.Report(++completed);
                continue;
            }

            var snapshot = EvidenceOutput.HashFileAndLength(item.File, cancellationToken);
            Boolean matches = snapshot.Bytes == item.Record.Bytes &&
                snapshot.Sha256.Equals(item.Record.Sha256, StringComparison.OrdinalIgnoreCase);
            (matches ? matching : changed).Add(item.Relative);
            completedFiles?.Report(++completed);
        }

        String[] final = EvidenceFiles.Enumerate(root, cancellationToken)
            .Select(file => EvidenceFiles.ToManifestPath(root, file)).ToArray();
        if (!final.SequenceEqual(actual, StringComparer.Ordinal))
        {
            throw new InvalidDataException("Evidence file list changed during verification.");
        }

        // Recheck files reported as matching before returning a successful result.
        // Progress callbacks or concurrent writers may have modified earlier files.
        HashSet<String> matchingPaths = new HashSet<String>(matching, comparer);
        foreach (var item in validated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!matchingPaths.Contains(item.Relative))
            {
                continue;
            }

            EvidenceFiles.RejectLinkedAncestors(item.File);
            var snapshot = EvidenceOutput.HashFileAndLength(item.File, cancellationToken);
            if (snapshot.Bytes != item.Record.Bytes ||
                !snapshot.Sha256.Equals(item.Record.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Evidence file contents changed during verification: " + item.Relative);
            }
        }

        String[] verifiedInventory = EvidenceFiles.Enumerate(root, cancellationToken)
            .Select(file => EvidenceFiles.ToManifestPath(root, file)).ToArray();
        if (!verifiedInventory.SequenceEqual(actual, StringComparer.Ordinal))
        {
            throw new InvalidDataException("Evidence file list changed during verification.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        HashSet<String> recorded = new HashSet<String>(validated.Select(item => item.Relative), comparer);
        return (manifest, matching.ToArray(), changed.ToArray(), missing.ToArray(),
            actual.Where(path => !recorded.Contains(path)).ToArray());
    }

    /// <summary>Checks evidence and returns a named result for application workflows.</summary>
    public static ArchiveVerificationResult VerifyWithResult(
        String input, String manifestFile, String? expectedDigest = null,
        CancellationToken cancellationToken = default,
        IProgress<Int32>? completedFiles = null)
    {
        var result = Verify(input, manifestFile, expectedDigest, cancellationToken, completedFiles);
        return new ArchiveVerificationResult(result.Manifest, result.Matching,
            result.Changed, result.Missing, result.Unexpected, expectedDigest is not null);
    }

    /// <summary>Validates manifest metadata without checking the original evidence files.</summary>
    public static Manifest InspectManifest(String manifestFile, String? expectedDigest = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestFile);
        if (expectedDigest is not null && (expectedDigest.Length != 64 || !expectedDigest.All(Uri.IsHexDigit)))
        {
            throw new ArgumentException("Expected SHA-256 must be exactly 64 hexadecimal characters.");
        }

        // Reject linked manifest paths and hash exactly the bytes being parsed.
        EvidenceFiles.RejectLinkedAncestors(manifestFile);
        Byte[] manifestBytes = ReadManifestBytes(manifestFile, cancellationToken);
        EvidenceFiles.RejectLinkedAncestors(manifestFile);
        ValidateManifestDigest(manifestBytes, expectedDigest);

        cancellationToken.ThrowIfCancellationRequested();
        using JsonDocument document = ParseManifestDocument(manifestBytes);
        RejectDuplicateJsonProperties(document.RootElement, cancellationToken);
        RequireManifestProperties(document.RootElement, cancellationToken);
        Manifest manifest = DeserializeManifest(document.RootElement);
        ValidateManifestSchema(manifest);
        HashSet<String> paths = new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        foreach (FileRecord entry in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateFileMetadata(entry);
            EvidenceFiles.ValidateManifestPath(entry.Path);
            if (!paths.Add(entry.Path))
            {
                throw new InvalidDataException("Manifest contains duplicate file paths.");
            }
        }

        ValidatePortableManifestTree(paths, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return manifest;
    }

    private static Manifest DeserializeManifest(JsonElement root)
    {
        try
        {
            return root.Deserialize<Manifest>(
                new JsonSerializerOptions
                {
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
                })
                ?? throw new InvalidDataException("Invalid manifest.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The manifest contains unsupported fields or invalid metadata values. Choose a valid evidence manifest file.", exception);
        }
    }

    private static JsonDocument ParseManifestDocument(Byte[] manifestBytes)
    {
        try
        {
            return JsonDocument.Parse(manifestBytes);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The manifest is not valid JSON. Choose an intact evidence manifest file.", exception);
        }
    }

    private static void RequireManifestProperties(JsonElement root, CancellationToken cancellationToken)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("SchemaVersion", out _) ||
            !root.TryGetProperty("SubmissionId", out _) ||
            !root.TryGetProperty("RecordedUtc", out _) ||
            !root.TryGetProperty("Files", out JsonElement files) ||
            files.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Manifest is missing required metadata.");
        }

        foreach (JsonElement entry in files.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.ValueKind != JsonValueKind.Object ||
                !entry.TryGetProperty("Path", out _) ||
                !entry.TryGetProperty("Sha256", out _) ||
                !entry.TryGetProperty("Bytes", out _))
            {
                throw new InvalidDataException("Manifest file entry is missing required metadata.");
            }
        }
    }

    private static void ValidateGeneratedManifest(String path, Manifest expected, CancellationToken cancellationToken)
    {
        Manifest actual = InspectManifest(path, null, cancellationToken);
        if (actual.SchemaVersion != expected.SchemaVersion ||
            !String.Equals(actual.SubmissionId, expected.SubmissionId, StringComparison.Ordinal) ||
            actual.RecordedUtc != expected.RecordedUtc ||
            actual.Files.Length != expected.Files.Length)
        {
            throw new InvalidDataException("Generated manifest does not match the collected evidence.");
        }

        for (Int32 index = 0; index < expected.Files.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileRecord original = expected.Files[index];
            FileRecord generated = actual.Files[index];
            if (generated is null ||
                !String.Equals(original.Path, generated.Path, StringComparison.Ordinal) ||
                !String.Equals(original.Sha256, generated.Sha256, StringComparison.Ordinal) ||
                original.Bytes != generated.Bytes)
            {
                throw new InvalidDataException("Generated manifest contains unexpected file metadata.");
            }
        }
    }

    private static void ValidateManifestDigest(Byte[] manifestBytes, String? expectedDigest)
    {
        if (expectedDigest is null)
        {
            return;
        }

        String actualDigest = Convert.ToHexString(SHA256.HashData(manifestBytes));
        if (!actualDigest.Equals(expectedDigest, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Manifest SHA-256 does not match the supplied digest.");
        }
    }

    private static void ValidateManifestSchema(Manifest manifest)
    {
        if (manifest.SchemaVersion != 1 || manifest.Files is null ||
            manifest.Files.Length == 0 || String.IsNullOrWhiteSpace(manifest.SubmissionId) ||
            manifest.RecordedUtc == default || manifest.RecordedUtc.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException("Unsupported or invalid manifest.");
        }
    }

    private static void ValidateManifestEntries(
        String root,
        FileRecord[] entries,
        HashSet<String> expected,
        List<(String File, String Relative, FileRecord Record)> validated,
        CancellationToken cancellationToken)
    {
        // Validate all entries before reporting any successful matches.
        foreach (FileRecord entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateFileMetadata(entry);

            String file = EvidenceFiles.Resolve(root, entry.Path);
            String relative = EvidenceFiles.ToManifestPath(root, file);
            if (!expected.Add(relative))
            {
                throw new InvalidDataException("Manifest contains duplicate file paths.");
            }

            validated.Add((file, relative, entry));
        }
    }

    private static void ValidateFileMetadata(FileRecord entry)
    {
        if (entry is null || entry.Bytes < 0 ||
            String.IsNullOrEmpty(entry.Sha256) ||
            entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("Manifest contains invalid file metadata.");
        }
    }

    private static void ValidatePortableManifestTree(IEnumerable<String> paths, CancellationToken cancellationToken)
    {
        Dictionary<String, String> names = new Dictionary<String, String>(StringComparer.OrdinalIgnoreCase);
        HashSet<String> files = new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        HashSet<String> directories = new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        foreach (String path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            String[] segments = path.Split('/');
            String prefix = String.Empty;
            for (Int32 index = 0; index < segments.Length; index++)
            {
                prefix = index == 0 ? segments[index] : prefix + "/" + segments[index];
                // Use normalized keys for every prefix, not only complete filenames:
                // decomposed/composed Unicode directory names may collapse on restore.
                String portableKey = prefix.Normalize(NormalizationForm.FormC);
                ValidatePortablePathPrefix(names, files, directories, portableKey, prefix,
                    index < segments.Length - 1);
            }
        }
    }

    private static void ValidatePortablePathPrefix(
        Dictionary<String, String> names,
        HashSet<String> files,
        HashSet<String> directories,
        String portableKey,
        String prefix,
        Boolean isDirectory)
    {
        if (names.TryGetValue(portableKey, out String? existing) &&
            !String.Equals(existing, prefix, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Manifest contains case-colliding path segments or Unicode-normalization equivalents.");
        }

        names.TryAdd(portableKey, prefix);

        if (isDirectory)
        {
            if (files.Contains(portableKey))
            {
                throw new InvalidDataException("Manifest path is both a file and a directory.");
            }

            directories.Add(portableKey);
            return;
        }

        if (directories.Contains(portableKey))
        {
            throw new InvalidDataException("Manifest path is both a file and a directory.");
        }

        files.Add(portableKey);
    }

    private static void RejectDuplicateJsonProperties(JsonElement element, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            RejectDuplicateObjectProperties(element, cancellationToken);
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                RejectDuplicateJsonProperties(item, cancellationToken);
            }
        }
    }

    private static void RejectDuplicateObjectProperties(JsonElement element, CancellationToken cancellationToken)
    {
        HashSet<String> names = new HashSet<String>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!names.Add(property.Name))
            {
                throw new InvalidDataException("Manifest contains duplicate JSON property names.");
            }

            RejectDuplicateJsonProperties(property.Value, cancellationToken);
        }
    }

    private static Byte[] ReadManifestBytes(String path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using FileStream stream = File.OpenRead(path);
        Int64 initialLength = stream.Length;
        if (initialLength > MaxManifestBytes)
        {
            throw new InvalidDataException("Manifest exceeds the 64 MiB size limit.");
        }

        DateTime lastWriteBefore = File.GetLastWriteTimeUtc(path);
        if (initialLength == 0)
        {
            throw new InvalidDataException("Manifest is empty. Choose a valid evidence manifest.");
        }

        Byte[] bytes = new Byte[(Int32)initialLength];
        Int32 offset = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Int32 count = Math.Min(128 * 1024, bytes.Length - offset);
            try
            {
                stream.ReadExactly(bytes.AsSpan(offset, count));
            }
            catch (EndOfStreamException exception)
            {
                throw new InvalidDataException("Manifest was truncated while being read. Choose an intact evidence manifest file.", exception);
            }
            offset += count;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (stream.ReadByte() != -1 || stream.Length != bytes.Length)
        {
            throw new InvalidDataException("Manifest changed length while being read.");
        }

        if (File.GetLastWriteTimeUtc(path) != lastWriteBefore)
        {
            throw new InvalidDataException("Manifest was modified while being read.");
        }

        return bytes;
    }
}
