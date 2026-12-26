using System.Text;

namespace InterviewFingerprint.Classes;

/// <summary>
/// Enumerates evidence files without traversing symbolic links or junctions.
/// Manifest paths are canonical, relative and separated with forward slashes.
/// </summary>
public static class EvidenceFiles
{
    public static IReadOnlyList<String> Enumerate(String root)
    {
        return Enumerate(root, CancellationToken.None);
    }

    /// <summary>Enumerates evidence with cooperative cancellation between filesystem entries.</summary>
    public static IReadOnlyList<String> Enumerate(String root, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        String fullRoot = Path.GetFullPath(root);
        RejectLinkedAncestors(fullRoot);

        List<String> files = new List<String>();
        // Check every entry, not only files: case-colliding directories or a
        // file/directory pair can merge or conflict when restored on Windows.
        HashSet<String> portableEntries = new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        Stack<String> pending = new Stack<String>();
        pending.Push(fullRoot);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            String directory = pending.Pop();
            RejectLinkedAncestors(directory);
            foreach (String entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException("Evidence contains a symbolic link or junction: " + entry);
                }

                String relative = ToManifestPath(fullRoot, entry);
                // Some filesystems normalize Unicode names, so visually identical
                // NFC/NFD paths must not be archived as separate evidence entries.
                String portableKey = relative.Normalize(NormalizationForm.FormC);
                if (!portableEntries.Add(portableKey))
                {
                    throw new InvalidDataException(
                        "Evidence contains case- or Unicode-normalization-colliding file or directory paths.");
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                }
                else
                {
                    files.Add(entry);
                }
            }
        }

        String[] ordered = files.OrderBy(path => path, StringComparer.Ordinal).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return ordered;
    }

    /// <summary>
    /// Converts an actual file path to the manifest's unambiguous slash-separated format.
    /// A literal backslash in a Unix filename cannot be represented by this schema.
    /// </summary>
    public static String ToManifestPath(String root, String file)
    {
        String fullRoot = Path.GetFullPath(root);
        String fullFile = Path.GetFullPath(file);
        RejectLinkedAncestors(fullRoot);
        RejectLinkedAncestors(fullFile);
        String relative = Path.GetRelativePath(fullRoot, fullFile);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (relative == "." || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, comparison) ||
            Path.IsPathRooted(relative))
        {
            throw new InvalidDataException("Evidence file is outside the root.");
        }

        if (!OperatingSystem.IsWindows() && relative.Contains('\\'))
        {
            throw new InvalidDataException(
                "Evidence filename contains a literal backslash and cannot be represented in the manifest.");
        }

        // Colons can identify NTFS alternate data streams on Windows. Reject them
        // on every platform so a Unix-created manifest cannot name an ADS.
        if (relative.Contains(':'))
        {
            throw new InvalidDataException("Evidence filename contains a colon and is not portable in the manifest.");
        }

        String canonical = relative.Replace(Path.DirectorySeparatorChar, '/');
        ValidatePortableSegments(canonical);
        return canonical;
    }

    public static String Resolve(String root, String relative)
    {
        ValidateManifestPath(relative);
        String fullRoot = Path.GetFullPath(root);
        String file = Path.GetFullPath(Path.Combine(fullRoot,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        String withinRoot = Path.GetRelativePath(fullRoot, file);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (withinRoot == "." || withinRoot == ".." ||
            withinRoot.StartsWith(".." + Path.DirectorySeparatorChar, comparison) ||
            Path.IsPathRooted(withinRoot))
        {
            throw new InvalidDataException("Manifest contains a path outside the root.");
        }

        String current = fullRoot;
        RejectLinkedAncestors(current);
        foreach (String segment in withinRoot.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            RejectLinkIfPresent(current);
        }

        return file;
    }

    /// <summary>Validates a portable manifest path without accessing the filesystem.</summary>
    public static void ValidateManifestPath(String relative)
    {
        if (String.IsNullOrWhiteSpace(relative) ||
            relative.Contains('\\') ||
            relative.Contains(':') ||
            Path.IsPathRooted(relative))
        {
            throw new InvalidDataException("Manifest contains an invalid relative path.");
        }

        String[] segments = relative.Split('/');
        if (segments.Any(segment => segment is "" or "." or ".."))
        {
            throw new InvalidDataException("Manifest contains a non-canonical relative path.");
        }

        ValidatePortableSegments(relative);
    }

    // Windows treats these names as devices even when followed by an extension.
    // Validate on every platform so a Unix archive is portable to Windows.
    private static void ValidatePortableSegments(String relative)
    {
        foreach (String segment in relative.Split('/'))
        {
            if (segment.EndsWith(' ') || segment.EndsWith('.') ||
                segment.Any(character => character < ' ' || "\"<>|?*".Contains(character)))
            {
                throw new InvalidDataException("Evidence path contains a non-portable Windows filename.");
            }

            String stem = segment.Split('.')[0];
            Boolean reserved = stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
                (stem.Length == 4 &&
                 (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                  stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
                 "123456789¹²³".Contains(stem[3]));
            if (reserved)
            {
                throw new InvalidDataException("Evidence path contains a Windows device name.");
            }
        }
    }

    public static void RejectLinkedAncestors(String path)
    {
        String current = Path.GetFullPath(path);
        while (true)
        {
            RejectLinkIfPresent(current);

            String? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
            if (String.IsNullOrEmpty(parent) || parent == current)
            {
                break;
            }

            current = parent;
        }
    }

    // Exists() follows links and returns false for dangling symlinks.
    // Read attributes directly so even a link with a missing target is rejected.
    private static void RejectLinkIfPresent(String path)
    {
        try
        {
            RejectLink(path);
        }
        catch (FileNotFoundException)
        {
            // A not-yet-created evidence destination is permitted.
        }
        catch (DirectoryNotFoundException)
        {
            // A not-yet-created intermediate directory is permitted.
        }
    }

    private static void RejectLink(String path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Evidence path contains a symbolic link or junction: " + path);
        }
    }
}
