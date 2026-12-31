using InterviewFingerprint.Classes;
using InterviewFingerprint.Records;
using System.Globalization;
using System.Text.Json;
using SkiaSharp;

namespace InterviewFingerprint;

internal static class Program
{
    private const Int32 PayloadBits = 64;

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
                case "submission-create":
                {
                    return CreateSubmission(options);
                }
                case "submission-list":
                {
                    return ListSubmissions(options);
                }
                case "submission-show":
                {
                    return ShowSubmission(options);
                }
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

    private static SubmissionStore OpenSubmissionStore(Dictionary<String, String> options)
    {
        return options.TryGetValue("directory", out String? directory)
            ? new SubmissionStore(directory) : new SubmissionStore();
    }

    private static Int32 CreateSubmission(Dictionary<String, String> options)
    {
        options.TryGetValue("employer", out String? employer);
        SubmissionRecord record = OpenSubmissionStore(options).Create(Required(options, "title"), employer);
        Console.WriteLine(JsonSerializer.Serialize(record));
        return 0;
    }

    private static Int32 ListSubmissions(Dictionary<String, String> options)
    {
        Console.WriteLine(JsonSerializer.Serialize(OpenSubmissionStore(options).List()));
        return 0;
    }

    private static Int32 ShowSubmission(Dictionary<String, String> options)
    {
        Console.WriteLine(JsonSerializer.Serialize(OpenSubmissionStore(options).Load(Required(options, "id"))));
        return 0;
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

    private static Int32 CreateArchive(Dictionary<String, String> options)
    {
        String input = Required(options, "in");
        String output = Required(options, "out");
        String id = Required(options, "id");
        if (!Directory.Exists(input))
        {
            throw new ArgumentException("--in must be a directory.");
        }

        using CancellationTokenSource cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArguments) =>
        {
            eventArguments.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            IProgress<Int32>? progress = ConsoleArchiveProgress.Start("Creating file record", "files recorded");
            (Manifest Manifest, String Sha256) result = EvidenceArchive.Create(input, output, id, cancellation.Token, progress);
            Console.WriteLine($"Archived {result.Manifest.Files.Length} file hashes: {JsonSerializer.Serialize(output)}");
            Console.WriteLine($"Manifest SHA-256: {result.Sha256}");
            Console.WriteLine("Preserve the manifest digest independently with the original files, email headers, and a trustworthy external timestamp.");
            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Archive creation cancelled. No evidence files were modified.");
            return 2;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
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

    private static Int32 CheckArchive(Dictionary<String, String> options)
    {
        String input = Required(options, "in");
        String manifestFile = Required(options, "manifest");
        if (!Directory.Exists(input))
        {
            throw new ArgumentException("--in must be an existing directory.");
        }

        String? expectedDigest = GetExpectedManifestDigest(options);
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArguments) =>
        {
            eventArguments.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            IProgress<Int32>? progress = ConsoleArchiveProgress.Start("Checking file record", "recorded entries checked");
            var result = EvidenceArchive.Verify(input, manifestFile, expectedDigest, cancellation.Token, progress);
            if (expectedDigest is null)
            {
                Console.Error.WriteLine("No independently recorded manifest digest was supplied. File matches do not establish manifest authenticity.");
            }

            if (result.Changed.Length > 0 || result.Missing.Length > 0)
            {
                Console.Error.WriteLine($"Evidence differences: {result.Changed.Length} changed, {result.Missing.Length} missing.");
                foreach (String relative in result.Changed)
                {
                    Console.Error.WriteLine($"Changed: {JsonSerializer.Serialize(relative)}");
                }

                foreach (String relative in result.Missing)
                {
                    Console.Error.WriteLine($"Missing: {JsonSerializer.Serialize(relative)}");
                }
            }

            return ReportArchiveResults(result.Manifest, result.Matching, result.Unexpected);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Archive verification cancelled. No evidence files were modified.");
            return 2;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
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
        Manifest manifest, String[] matching, String[] unexpected)
    {
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<String> matchedPaths = new HashSet<String>(matching, comparer);
        foreach (FileRecord record in manifest.Files)
        {
            Boolean matches = matchedPaths.Contains(record.Path);
            Console.WriteLine($"{(matches ? "OK" : "CHANGED/MISSING")} {JsonSerializer.Serialize(record.Path)}");
        }

        foreach (String relative in unexpected)
        {
            Console.WriteLine($"EXTRA {JsonSerializer.Serialize(relative)}");
        }

        Console.WriteLine($"{matching.Length}/{manifest.Files.Length} match; {unexpected.Length} unrecorded files");
        return matching.Length == manifest.Files.Length && unexpected.Length == 0 ? 0 : 1;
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
            "submission-create" => ["title", "employer", "directory"],
            "submission-list" => ["directory"],
            "submission-show" => ["id", "directory"],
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
    private static String WriteNewFileAtomically(
        String output, Action<FileStream> write, Int64? maxBytes = null,
        Action<String>? validate = null)
    {
        return EvidenceOutput.WriteNewFileAtomically(output, write, maxBytes, validate);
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
          submission-create --title TITLE [--employer NAME] [--directory PRIVATE_FOLDER]
          submission-list [--directory PRIVATE_FOLDER]
          submission-show --id ID [--directory PRIVATE_FOLDER]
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
