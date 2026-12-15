using System.Security.Cryptography;

namespace InterviewFingerprint.Classes;

public static class EvidenceOutput
{
    // Publish a completed file by renaming it within the same directory.
    // Return the digest of the completed temporary file, not a later re-read
    // of a published destination that another process may have changed.
    // File.Move without overwrite preserves an existing destination.
    public static String WriteNewFileAtomically(
        String output, Action<FileStream> write, Int64? maxBytes = null,
        Action<String>? validate = null)
    {
        return WriteNewFileAtomically(output, write, maxBytes, validate, CancellationToken.None);
    }

    /// <summary>
    /// Cancels publication before the final move; callbacks must cooperate with cancellation themselves.
    /// </summary>
    public static String WriteNewFileAtomically(
        String output, Action<FileStream> write, Int64? maxBytes,
        Action<String>? validate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(output);
        ArgumentNullException.ThrowIfNull(write);
        if (maxBytes.HasValue && maxBytes.Value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        String fullOutput = Path.GetFullPath(output);
        String directory = Path.GetDirectoryName(fullOutput)!;
        EvidenceFiles.RejectLinkedAncestors(fullOutput);
        if (File.Exists(fullOutput) || Directory.Exists(fullOutput))
        {
            throw new IOException("The output already exists. Choose a different output filename.");
        }

        String temporary = Path.Combine(directory,
            "." + Path.GetFileName(fullOutput) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        Boolean ownsTemporary = false;
        try
        {
            using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                write(stream);
                cancellationToken.ThrowIfCancellationRequested();
                if (maxBytes.HasValue && stream.Length > maxBytes.Value)
                {
                    throw new InvalidDataException("Output exceeds the permitted size limit.");
                }

                stream.Flush(flushToDisk: true);
            }

            EvidenceFiles.RejectLinkedAncestors(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            validate?.Invoke(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            EvidenceFiles.RejectLinkedAncestors(temporary);
            (String Sha256, Int64 Bytes) snapshot = HashFileAndLength(temporary, cancellationToken);
            if (maxBytes.HasValue && snapshot.Bytes > maxBytes.Value)
            {
                throw new InvalidDataException("Output exceeds the permitted size limit after validation.");
            }
            EvidenceFiles.RejectLinkedAncestors(directory);
            EvidenceFiles.RejectLinkedAncestors(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, fullOutput);
            ownsTemporary = false;
            return snapshot.Sha256;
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

    public static (String Sha256, Int64 Bytes) HashFileAndLength(String path)
    {
        return HashFileAndLength(path, CancellationToken.None);
    }

    /// <summary>
    /// Hashes evidence incrementally so callers can cancel large file operations.
    /// </summary>
    public static (String Sha256, Int64 Bytes) HashFileAndLength(
        String path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EvidenceFiles.RejectLinkedAncestors(path);
        using FileStream file = File.OpenRead(path);
        Int64 lengthBefore = file.Length;
        DateTime lastWriteBefore = File.GetLastWriteTimeUtc(path);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Byte[] buffer = new Byte[128 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Int32 count = file.Read(buffer, 0, buffer.Length);
            if (count == 0)
            {
                break;
            }

            hash.AppendData(buffer, 0, count);
        }

        cancellationToken.ThrowIfCancellationRequested();
        EvidenceFiles.RejectLinkedAncestors(path);
        String digest = Convert.ToHexString(hash.GetHashAndReset());
        if (file.Position != lengthBefore || file.Length != lengthBefore)
        {
            throw new IOException("Evidence file changed size while being hashed: " + path);
        }

        if (File.GetLastWriteTimeUtc(path) != lastWriteBefore)
        {
            throw new IOException("Evidence file was modified while being hashed: " + path);
        }

        return (digest, lengthBefore);
    }
}
