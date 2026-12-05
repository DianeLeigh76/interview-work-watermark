using InterviewFingerprint.Classes;
using InterviewFingerprint.Records;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace InterviewFingerprint;

internal static class Program
{
    private const Int32 PayloadBits = 64;
    private const Int64 MaxManifestBytes = 64L * 1024 * 1024;

    public static Int32 Main(String[] arguments)
    {
        try
        {
            if (arguments.Length == 0)
            {
                if (Console.IsInputRedirected)
                {
                    Usage();
                    return 2;
                }

                return InteractiveMenu.Run(Main);
            }
            String command = arguments[0].ToLowerInvariant();
            var options = Parse(arguments.Skip(1).ToArray());
            ValidateOptions(command, options);
            switch (command)
            {
                case "mark":
                {
                    return MarkImage(options);
                }
                case "verify":
                {
                    return VerifyImage(options);
                }
                case "code-fingerprint":
                {
                    return FingerprintCode(options);
                }
                case "compare-code":
                {
                    return CompareCode(options);
                }
                case "archive":
                {
                    return CreateArchive(options);
                }
                case "check-archive":
                {
                    return CheckArchive(options);
                }
                default:
                {
                    Usage();
                    return 2;
                }
            }
        }
        catch (Exception problem)
        {
            Console.Error.WriteLine($"Error: {JsonSerializer.Serialize(problem.Message)}");
            return 2;
        }
    }

    private static Int32 MarkImage(Dictionary<String, String> options)
    {
        String input = Required(options, "in");
        String output = Required(options, "out");
        String key = Secret();
        String id = Required(options, "id");
        Double strength = GetStrength(options);
        CheckDistinct(input, output);
        String outputDirectory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        // Do not silently place a marked image through a linked output parent.
        EvidenceFiles.RejectLinkedAncestors(outputDirectory);
        EvidenceFiles.RejectLinkedAncestors(input);
        using SKBitmap image = SKBitmap.Decode(input) ?? throw new InvalidDataException("Unable to decode input image.");
        EvidenceFiles.RejectLinkedAncestors(input);
        Byte[] payload = Watermark.Payload(key, id);
        // AI: fixed missing automatic output verification.
        // Watermark.Mark(image, Watermark.Payload(key, id), strength);
        Watermark.Mark(image, payload, strength);
        if (!Watermark.IsVerified(Watermark.Verify(image, payload)))
        {
            throw new InvalidDataException("The marked image did not pass verification. Try a different image or strength. No output was written.");
        }
        Directory.CreateDirectory(outputDirectory);
        EvidenceFiles.RejectLinkedAncestors(outputDirectory);
        String markedDigest;
        using (SKImage marked = SKImage.FromBitmap(image))
        using (SKData encoded = marked.Encode(SKEncodedImageFormat.Png, 100))
        {
            // A failed PNG write must not publish a partial marked image.
            markedDigest = WriteNewFileAtomically(output, stream =>
            {
                encoded.SaveTo(stream);
            }, validate: temporary => VerifyEncodedImage(temporary, payload));
        }
        Console.WriteLine($"Marked PNG: {JsonSerializer.Serialize(output)}");
        Console.WriteLine($"SHA-256: {markedDigest}");
        Console.WriteLine("Keep the secret key private. Test verification on the delivered copy.");
        return 0;
    }

    private static void VerifyEncodedImage(String path, Byte[] payload)
    {
        using SKBitmap decoded = SKBitmap.Decode(path)
            ?? throw new InvalidDataException("Unable to read the saved PNG. No output was published.");
        if (!Watermark.IsVerified(Watermark.Verify(decoded, payload)))
        {
            throw new InvalidDataException("The saved PNG did not pass watermark verification. Try a different image or strength. No output was published.");
        }
    }

    private static Int32 FingerprintCode(Dictionary<String, String> options)
    {
        var result = CodeAnalysis.Fingerprint(Required(options, "in"));
        Console.WriteLine($"Exact SHA-256: {result.ExactSha256}");
        Console.WriteLine($"Syntax token SHA-256: {result.SyntaxSha256}");
        Console.WriteLine($"Tokens: {result.TokenCount}");
        Console.WriteLine("Syntax fingerprint ignores comments and spacing; it does not prove authorship.");
        return 0;
    }

    private static Int32 CompareCode(Dictionary<String, String> options)
    {
        var result = CodeAnalysis.Compare(Required(options, "a"), Required(options, "b"));
        Console.WriteLine($"Syntax-identical: {result.SyntaxIdentical}");
        Console.WriteLine($"Shared five-token shingles (Jaccard): {result.Jaccard:P2}");
        Console.WriteLine($"Containment of smaller shingle set: {result.Containment:P2}");
        Console.WriteLine($"Tokens A/B: {result.TokenCountA}/{result.TokenCountB}");
        if (result.TokenCountA < 5 || result.TokenCountB < 5)
        {
            Console.WriteLine("WARNING: Too few tokens for reliable five-token shingle comparison.");
        }

        Console.WriteLine("Similarity is supporting investigative evidence only, not proof of copying.");
        return 0;
    }

    private static void RequireOutputOutsideSource(String fullInput, String fullOutput)
    {
        String outputRelative = Path.GetRelativePath(fullInput, fullOutput);
        if (outputRelative == "." ||
            (outputRelative != ".." &&
             !outputRelative.StartsWith(".." + Path.DirectorySeparatorChar, PathComparison) &&
             !Path.IsPathRooted(outputRelative)))
        {
            throw new ArgumentException("Output must be outside the source directory.");
        }
    }

    private static FileRecord[] CollectArchiveFileRecords(String fullInput)
    {
        return EvidenceFiles.Enumerate(fullInput)
            .Order(StringComparer.Ordinal)
            .Select(file =>
            {
                // Recheck links around hashing to narrow the replacement window.
                EvidenceFiles.RejectLinkedAncestors(file);
                var snapshot = HashFileAndLength(file);
                EvidenceFiles.RejectLinkedAncestors(file);
                return new FileRecord(EvidenceFiles.ToManifestPath(fullInput, file),
                    snapshot.Sha256, snapshot.Bytes);
            }).ToArray();
    }

    private static String[] EnumerateManifestPaths(String root)
    {
        return EvidenceFiles.Enumerate(root)
            .Select(file => EvidenceFiles.ToManifestPath(root, file))
            .ToArray();
    }

    private static void ValidateArchiveInventory(String fullInput, FileRecord[] files)
    {
        HashSet<String> archivedPaths = new HashSet<String>(
            files.Select(entry => entry.Path), StringComparer.Ordinal);
        String[] finalArchivePaths = EnumerateManifestPaths(fullInput);
        if (!archivedPaths.SetEquals(finalArchivePaths))
        {
            throw new InvalidDataException("Evidence file list changed during archive creation.");
        }
    }

    private static Int32 CreateArchive(Dictionary<String, String> options)
    {
        String input = Required(options, "in");
        String output = Required(options, "out");
        String id = Required(options, "id");
        if (!Directory.Exists(input))
        {
            throw new ArgumentException("--in must be a directory.");
        }
        String fullInput = Path.GetFullPath(input);
        String fullOutput = Path.GetFullPath(output);
        RequireOutputOutsideSource(fullInput, fullOutput);
        // An output path through a linked parent can alias the source tree.
        // Reject it before hashing so the manifest cannot become part of its own evidence.
        EvidenceFiles.RejectLinkedAncestors(Path.GetDirectoryName(fullOutput)!);
        FileRecord[] files = CollectArchiveFileRecords(fullInput);
        if (files.Length == 0)
        {
            throw new InvalidDataException("Cannot archive an empty evidence directory.");
        }

        // A file added or removed while other evidence was being hashed
        // must not silently produce a manifest missing part of the submission.
        // This is a best-effort inventory check, not an atomic snapshot.
        ValidateArchiveInventory(fullInput, files);

        var record = new Manifest(1, id, DateTimeOffset.UtcNow, files);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutput)!);
        // Recheck after creating parents: a linked directory could otherwise
        // redirect the manifest into the evidence tree during hashing.
        EvidenceFiles.RejectLinkedAncestors(Path.GetDirectoryName(fullOutput)!);
        // Write a complete temporary manifest before publishing it. A failed
        // serialization must not leave a partial file at the requested path.
        String manifestDigest = WriteNewFileAtomically(fullOutput, stream =>
        {
            JsonSerializer.Serialize(stream, record, new JsonSerializerOptions { WriteIndented = true });
        }, MaxManifestBytes);
        Console.WriteLine($"Archived {files.Length} file hashes: {JsonSerializer.Serialize(output)}");
        Console.WriteLine($"Manifest SHA-256: {manifestDigest}");
        Console.WriteLine("Preserve the manifest digest independently with the original files, email headers, and a trustworthy external timestamp.");
        return 0;
    }

    private static String? GetExpectedManifestDigest(Dictionary<String, String> options)
    {
        if (!options.TryGetValue("sha256", out String? digest))
        {
            return null;
        }

        if (digest.Length != 64 || !digest.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("--sha256 must be exactly 64 hexadecimal characters.");
        }

        return digest;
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

    private static Int32 CheckArchive(Dictionary<String, String> options)
    {
        String input = Required(options, "in");
        String manifestFile = Required(options, "manifest");
        if (!Directory.Exists(input))
        {
            throw new ArgumentException("--in must be an existing directory.");
        }

        // Reject a linked evidence root before any manifest entry can be reported as OK.
        EvidenceFiles.RejectLinkedAncestors(input);
        // Reject malformed digest arguments before opening an untrusted manifest.
        String? expectedDigest = GetExpectedManifestDigest(options);

        Manifest manifest = ReadValidatedManifest(manifestFile, expectedDigest);

        String root = Path.GetFullPath(input);
        // Reject case-only duplicates even on case-sensitive Unix hosts.
        HashSet<String> expected = new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        List<(String File, String Relative, FileRecord Record)> validated = new();

        ValidateManifestEntries(root, manifest.Files, expected, validated);

        // A manifest must not describe two differently cased directory names
        // or treat the same path as both a file and a directory.
        ValidatePortableManifestTree(validated.Select(item => item.Relative));

        // Validate the complete filesystem snapshot, including extra names and
        // links, before printing any successful verification records.
        String[] actualPaths = EnumerateManifestPaths(root);

        // Finish every hash check before printing successful records.
        // If a later file throws an I/O or link-validation error, no
        // earlier OK line should be mistaken for a completed verification.
        List<(String Relative, Boolean Matches)> results = CheckRecordedFiles(validated);

        // Re-enumerate after hashing. An addition, removal or link swap
        // during a long check must not yield an apparently complete report.
        // This remains a best-effort check, not an atomic snapshot.
        ValidateVerificationInventory(root, actualPaths);

        return ReportArchiveResults(results, actualPaths, expected, manifest.Files.Length);
    }

    private static Manifest ReadValidatedManifest(String manifestFile, String? expectedDigest)
    {
        // Reject linked manifest paths and hash exactly the bytes being parsed.
        EvidenceFiles.RejectLinkedAncestors(manifestFile);
        Byte[] manifestBytes = ReadManifestBytes(manifestFile);
        EvidenceFiles.RejectLinkedAncestors(manifestFile);
        ValidateManifestDigest(manifestBytes, expectedDigest);

        using JsonDocument document = JsonDocument.Parse(manifestBytes);
        RejectDuplicateJsonProperties(document.RootElement);
        Manifest manifest = document.RootElement.Deserialize<Manifest>(
            new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })
            ?? throw new InvalidDataException("Invalid manifest.");
        ValidateManifestSchema(manifest);
        return manifest;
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
        List<(String File, String Relative, FileRecord Record)> validated)
    {
        // Validate all entries before reporting any successful matches.
        foreach (FileRecord entry in entries)
        {
            if (entry is null || entry.Bytes < 0 ||
                String.IsNullOrEmpty(entry.Sha256) ||
                entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("Manifest contains invalid file metadata.");
            }

            String file = EvidenceFiles.Resolve(root, entry.Path);
            String relative = EvidenceFiles.ToManifestPath(root, file);
            if (!expected.Add(relative))
            {
                throw new InvalidDataException("Manifest contains duplicate file paths.");
            }

            validated.Add((file, relative, entry));
        }
    }

    private static List<(String Relative, Boolean Matches)> CheckRecordedFiles(
        List<(String File, String Relative, FileRecord Record)> validated)
    {
        List<(String Relative, Boolean Matches)> results = new();
        foreach (var item in validated)
        {
            // Reject dangling links as unsafe evidence, not merely missing files.
            EvidenceFiles.RejectLinkedAncestors(item.File);
            Boolean matches = false;
            if (File.Exists(item.File))
            {
                var snapshot = HashFileAndLength(item.File);
                EvidenceFiles.RejectLinkedAncestors(item.File);
                matches = snapshot.Bytes == item.Record.Bytes &&
                    snapshot.Sha256.Equals(item.Record.Sha256, StringComparison.OrdinalIgnoreCase);
            }

            results.Add((item.Relative, matches));
        }

        return results;
    }

    private static void ValidateVerificationInventory(String root, String[] actualPaths)
    {
        StringComparer pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<String> initialPaths = new HashSet<String>(actualPaths, pathComparer);
        HashSet<String> finalPaths = new HashSet<String>(
            EnumerateManifestPaths(root), pathComparer);
        if (!initialPaths.SetEquals(finalPaths))
        {
            throw new InvalidDataException("Evidence file list changed during verification.");
        }
    }

    private static Int32 VerifyImage(Dictionary<String, String> options)
    {
        String input = Required(options, "in");
        EvidenceFiles.RejectLinkedAncestors(input);
        using SKBitmap image = SKBitmap.Decode(input)
            ?? throw new InvalidDataException("Unable to decode suspected image.");
        EvidenceFiles.RejectLinkedAncestors(input);
        Byte[] payload = Watermark.Payload(Secret(), Required(options, "id"));

        if (!options.TryGetValue("reference", out String? reference))
        {
            return ReportVerification(Watermark.Verify(image, payload));
        }

        EvidenceFiles.RejectLinkedAncestors(reference);
        using SKBitmap referenceImage = SKBitmap.Decode(reference)
            ?? throw new InvalidDataException("Unable to decode reference image.");
        EvidenceFiles.RejectLinkedAncestors(reference);
        return VerifyWithReference(image, referenceImage, payload);
    }

    private static Int32 VerifyWithReference(SKBitmap image, SKBitmap referenceImage, Byte[] payload)
    {
        var referenceResult = Watermark.Verify(referenceImage, payload);
        if (!Watermark.IsVerified(referenceResult))
        {
            Console.WriteLine("Reference image does not verify with this key and submission ID.");
            return ReportVerification(referenceResult);
        }

        if (image.Width == referenceImage.Width && image.Height == referenceImage.Height)
        {
            return ReportVerification(Watermark.Verify(image, payload));
        }

        return VerifyDifferentDimensions(image, referenceImage, payload);
    }

    private static Int32 VerifyDifferentDimensions(SKBitmap image, SKBitmap referenceImage, Byte[] payload)
    {
        Boolean cropMatched = Watermark.TryVerifyCropped(image, payload, referenceImage,
            out var croppedResult, out Int32 offsetX, out Int32 offsetY, out Int32 observedBits);
        if (cropMatched)
        {
            Console.WriteLine($"Found candidate crop offset ({offsetX}, {offsetY}); " +
                "this does not uniquely establish the crop position.");
            return ReportVerification(croppedResult, observedBits);
        }

        Boolean sameAspectRatio = (Int64)image.Width * referenceImage.Height ==
            (Int64)image.Height * referenceImage.Width;
        if (sameAspectRatio)
        {
            return VerifyResizedImage(image, referenceImage, payload);
        }

        Boolean withinCropLimits = image.Width <= referenceImage.Width &&
            image.Height <= referenceImage.Height &&
            referenceImage.Width - image.Width <= 64 &&
            referenceImage.Height - image.Height <= 64;
        if (!withinCropLimits)
        {
            throw new ArgumentException(
                "Aspect ratio differs and the image is outside supported crop limits.");
        }

        Console.WriteLine("No candidate crop offset met verification thresholds.");
        return ReportVerification(croppedResult, observedBits == 0 ? PayloadBits : observedBits);
    }

    private static Int32 VerifyResizedImage(SKBitmap image, SKBitmap referenceImage, Byte[] payload)
    {
        using SKBitmap resized = image.Resize(
            new SKImageInfo(referenceImage.Width, referenceImage.Height),
            SKSamplingOptions.Default)
            ?? throw new InvalidOperationException("Unable to resize image.");
        return ReportVerification(Watermark.Verify(resized, payload));
    }

    private static Int32 ReportArchiveResults(
        List<(String Relative, Boolean Matches)> results,
        String[] actualPaths,
        HashSet<String> expected,
        Int32 recordedFileCount)
    {
        Int32 matched = 0;
        Int32 errors = 0;
        foreach (var result in results)
        {
            Console.WriteLine($"{(result.Matches ? "OK" : "CHANGED/MISSING")} {JsonSerializer.Serialize(result.Relative)}");
            if (result.Matches)
            {
                matched++;
            }
            else
            {
                errors++;
            }
        }

        Int32 extras = 0;
        foreach (String relative in actualPaths)
        {
            if (!expected.Contains(relative))
            {
                Console.WriteLine($"EXTRA {JsonSerializer.Serialize(relative)}");
                extras++;
            }
        }

        Console.WriteLine($"{matched}/{recordedFileCount} match; {extras} unrecorded files");
        return errors == 0 && extras == 0 ? 0 : 1;
    }

    private static void ValidatePortableManifestTree(IEnumerable<String> paths)
    {
        Dictionary<String, String> names = new Dictionary<String, String>(StringComparer.OrdinalIgnoreCase);
        HashSet<String> files = new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        HashSet<String> directories = new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        foreach (String path in paths)
        {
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

    // Duplicate JSON keys can be interpreted differently by different parsers.
    // Reject them at every level before trusting any evidence metadata.
    private static void RejectDuplicateJsonProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            RejectDuplicateObjectProperties(element);
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                RejectDuplicateJsonProperties(item);
            }
        }
    }

    private static void RejectDuplicateObjectProperties(JsonElement element)
    {
        HashSet<String> names = new HashSet<String>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!names.Add(property.Name))
            {
                throw new InvalidDataException("Manifest contains duplicate JSON property names.");
            }

            RejectDuplicateJsonProperties(property.Value);
        }
    }

    private static Int32 ReportVerification(
        (Int32 MatchingBits, Double Agreement, Double Weakest) result, Int32 observedBits = PayloadBits)
    {
        Console.WriteLine($"Matched bits: {result.MatchingBits}/{observedBits} observed (of {PayloadBits} total)");
        Console.WriteLine($"Average vote agreement: {result.Agreement:P1}");
        Console.WriteLine($"Weakest bit agreement: {result.Weakest:P1}");
        Boolean valid = observedBits == PayloadBits
            ? Watermark.IsVerified(result)
            : Watermark.IsCropVerified(result, observedBits);
        Console.WriteLine($"Result: {(valid ? "MATCH" : "NOT VERIFIED")}");
        Console.WriteLine("This is supporting evidence, not a forensic or copyright determination.");
        return valid ? 0 : 1;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static Dictionary<String, String> Parse(String[] values)
    {
        var result = new Dictionary<String, String>(StringComparer.OrdinalIgnoreCase);
        for (Int32 index = 0; index < values.Length; index += 2)
        {
            if (!values[index].StartsWith("--") || index + 1 >= values.Length)
            {
                throw new ArgumentException("Expected --name value pairs.");
            }
            String name = values[index][2..];
            if (String.IsNullOrWhiteSpace(name) || !result.TryAdd(name, values[index + 1]))
            {
                throw new ArgumentException($"Empty or duplicate option: --{name}");
            }
        }

        return result;
    }

    private static void ValidateOptions(String command, Dictionary<String, String> options)
    {
        String[] allowed = command switch
        {
            "mark" => ["in", "out", "id", "strength"],
            "verify" => ["in", "id", "reference"],
            "code-fingerprint" => ["in"],
            "compare-code" => ["a", "b"],
            "archive" => ["in", "out", "id"],
            "check-archive" => ["in", "manifest", "sha256"],
            _ => []
        };

        foreach (String name in options.Keys)
        {
            if (!allowed.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Unknown option --{name} for {command}.");
            }
        }
    }

    private static String Required(Dictionary<String, String> options, String name) =>
        options.TryGetValue(name, out var value) && !String.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Missing --{name}");
    private static Double GetStrength(Dictionary<String, String> options)
    {
        if (!options.TryGetValue("strength", out String? value))
        {
            return 24;
        }

        if (!Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out Double parsed) ||
            parsed is < 8 or > 60 || Double.IsNaN(parsed))
        {
            throw new ArgumentException("--strength must be 8..60");
        }

        return parsed;
    }
    private static void CheckDistinct(String a, String b)
    {
        if (Path.GetFullPath(a).Equals(Path.GetFullPath(b), PathComparison))
        {
            throw new ArgumentException("Input and output must differ.");
        }
    }
    // Publish a completed file by renaming it within the same directory.
    // Return the digest of the completed temporary file, not a later re-read
    // of a published destination that another process may have changed.
    // File.Move without overwrite preserves an existing destination.
    private static String WriteNewFileAtomically(
        String output, Action<FileStream> write, Int64? maxBytes = null,
        Action<String>? validate = null)
    {
        String fullOutput = Path.GetFullPath(output);
        String directory = Path.GetDirectoryName(fullOutput)!;
        EvidenceFiles.RejectLinkedAncestors(directory);
        String temporary = Path.Combine(directory,
            "." + Path.GetFileName(fullOutput) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        Boolean ownsTemporary = false;
        try
        {
            using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                write(stream);
                if (maxBytes.HasValue && stream.Length > maxBytes.Value)
                {
                    throw new InvalidDataException("Manifest exceeds the 64 MiB size limit.");
                }

                stream.Flush(flushToDisk: true);
            }

            EvidenceFiles.RejectLinkedAncestors(temporary);
            validate?.Invoke(temporary);
            EvidenceFiles.RejectLinkedAncestors(temporary);
            String digest = HashFile(temporary);
            EvidenceFiles.RejectLinkedAncestors(directory);
            EvidenceFiles.RejectLinkedAncestors(temporary);
            File.Move(temporary, fullOutput);
            ownsTemporary = false;
            return digest;
        }
        finally
        {
            // AI: fixed cleanup of a temporary file not created by this invocation.
            // if (File.Exists(temporary))
            if (ownsTemporary && File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    // Read at most 64 MiB, including if the file grows while it is being read.
    // Hashing and parsing will use this same bounded byte snapshot.
    private static Byte[] ReadManifestBytes(String path)
    {
        using FileStream stream = File.OpenRead(path);
        if (stream.Length > MaxManifestBytes)
        {
            throw new InvalidDataException("Manifest exceeds the 64 MiB size limit.");
        }

        Byte[] bytes = new Byte[(Int32)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
        {
            throw new InvalidDataException("Manifest changed length while being read.");
        }

        return bytes;
    }

    private static String HashFile(String path)
    {
        return HashFileAndLength(path).Sha256;
    }

    private static (String Sha256, Int64 Bytes) HashFileAndLength(String path)
    {
        using FileStream file = File.OpenRead(path);
        Int64 lengthBefore = file.Length;
        String digest = Convert.ToHexString(SHA256.HashData(file));
        if (file.Position != lengthBefore || file.Length != lengthBefore)
        {
            throw new IOException("Evidence file changed size while being hashed: " + path);
        }

        return (digest, lengthBefore);
    }
    private static String Secret()
    {
        String? secret = Environment.GetEnvironmentVariable("IFP_SECRET");
        if (String.IsNullOrWhiteSpace(secret) || secret.Length < 16)
        {
            throw new ArgumentException("Set IFP_SECRET to a private random secret (at least 16 characters).");
        }
        return secret;
    }
    private static void Usage() => Console.WriteLine("""
        InterviewFingerprint — an experimental image fingerprint and evidence manifest tool
        Commands:
          mark          --in art.png --out marked.png --id submission-123 [--strength 24]
          verify        --in suspected.png --id submission-123 [--reference originally-marked.png]
          code-fingerprint --in file.cs
          compare-code  --a original.cs --b suspected.cs
          archive       --in submission-folder --out evidence.json --id submission-123
          check-archive --in submission-folder --manifest evidence.json [--sha256 MANIFEST_DIGEST]
        Set secret as IFP_SECRET environment variable for mark/verify;
        protect it and your manifests; don't commit secrets or private evidence to GitHub.
        """);

}
