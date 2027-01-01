using System.Text.Json;
using System.Text.Json.Serialization;
using InterviewFingerprint.Records;

namespace InterviewFingerprint.Classes;

/// <summary>
/// Stores submission metadata locally as separate JSON files. No evidence files or keys are stored here.
/// Metadata is not encrypted; use a private directory accessible only to the intended user.
/// </summary>
public sealed class SubmissionStore
{
    private const Int32 MaximumRecordBytes = 64 * 1024;
    private const Int32 MaximumFieldLength = 512;

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly String directory;

    public SubmissionStore() : this(GetDefaultDirectory())
    {
    }

    public SubmissionStore(String directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.directory = Path.GetFullPath(directory);
        EvidenceFiles.RejectLinkedAncestors(this.directory);
    }

    public static String GetDefaultDirectory()
    {
        String localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (String.IsNullOrWhiteSpace(localData))
        {
            throw new InvalidOperationException("No local application data folder is available. Choose a private submission folder.");
        }

        return Path.Combine(localData, "InterviewFingerprint", "Submissions");
    }

    /// <summary>Creates a new submission with a generated identifier, preserving all existing records.</summary>
    public SubmissionRecord Create(String title, String? employer = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        SubmissionRecord record = new SubmissionRecord(1, SubmissionIdentifiers.Create(),
            title.Trim(), String.IsNullOrWhiteSpace(employer) ? null : employer.Trim(), DateTimeOffset.UtcNow);
        SaveNew(record, cancellationToken);
        return record;
    }

    /// <summary>Saves a new record; never replaces a record with the same identifier.</summary>
    public void SaveNew(SubmissionRecord record, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(record);
        ValidateRecord(record);
        String path = RecordPath(record.Id);
        EnsureDirectory();
        EvidenceOutput.WriteNewFileAtomically(path,
            stream => JsonSerializer.Serialize(stream, record, JsonOptions),
            MaximumRecordBytes,
            temporary => VerifyWrittenRecord(temporary, record, cancellationToken),
            cancellationToken);
    }

    public SubmissionRecord Load(String identifier, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadRecord(RecordPath(identifier), identifier, cancellationToken);
    }

    /// <summary>Returns saved submissions, newest first, without modifying the storage directory.</summary>
    public IReadOnlyList<SubmissionRecord> List(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EvidenceFiles.RejectLinkedAncestors(directory);
        String[] paths;
        try
        {
            paths = Directory.GetFiles(directory, "*.json", SearchOption.TopDirectoryOnly);
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<SubmissionRecord>();
        }

        List<SubmissionRecord> records = new List<SubmissionRecord>();
        foreach (String path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            String identifier = Path.GetFileNameWithoutExtension(path);
            if (SubmissionIdentifiers.IsGeneratedIdentifier(identifier) &&
                String.Equals(Path.GetExtension(path), ".json", StringComparison.Ordinal))
            {
                records.Add(ReadRecord(path, identifier, cancellationToken));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return records.OrderByDescending(record => record.CreatedUtc)
            .ThenBy(record => record.Id, StringComparer.Ordinal).ToArray();
    }

    private void EnsureDirectory()
    {
        EvidenceFiles.RejectLinkedAncestors(directory);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        EvidenceFiles.RejectLinkedAncestors(directory);
    }

    private String RecordPath(String identifier)
    {
        if (!SubmissionIdentifiers.IsGeneratedIdentifier(identifier))
        {
            throw new ArgumentException("Choose a valid submission identifier.", nameof(identifier));
        }

        return Path.Combine(directory, identifier + ".json");
    }

    private static void VerifyWrittenRecord(String path, SubmissionRecord expected,
        CancellationToken cancellationToken)
    {
        if (ReadRecord(path, expected.Id, cancellationToken) != expected)
        {
            throw new InvalidDataException("The saved submission record did not match the original metadata.");
        }
    }

    private static SubmissionRecord ReadRecord(String path, String identifier,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EvidenceFiles.RejectLinkedAncestors(path);
        using FileStream stream = File.OpenRead(path);
        Int64 length = stream.Length;
        if (length > MaximumRecordBytes)
        {
            throw new InvalidDataException("Submission record exceeds the permitted size.");
        }

        Byte[] bytes = new Byte[(Int32)length];
        try
        {
            stream.ReadExactly(bytes);
        }
        catch (EndOfStreamException problem)
        {
            throw new InvalidDataException("Submission record was truncated while being read.", problem);
        }
        if (stream.ReadByte() != -1 || stream.Length != bytes.Length)
        {
            throw new InvalidDataException("Submission record changed while being read.");
        }

        EvidenceFiles.RejectLinkedAncestors(path);
        cancellationToken.ThrowIfCancellationRequested();
        SubmissionRecord record = DeserializeRecord(bytes);
        ValidateRecord(record);
        if (!String.Equals(record.Id, identifier, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Submission identifier does not match the saved filename.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return record;
    }

    private static SubmissionRecord DeserializeRecord(Byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Submission record must contain a JSON object.");
            }

            HashSet<String> fields = new HashSet<String>(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!fields.Add(property.Name))
                {
                    throw new InvalidDataException("Submission record contains duplicate metadata fields.");
                }
            }

            if (!fields.Contains(nameof(SubmissionRecord.SchemaVersion)) ||
                !fields.Contains(nameof(SubmissionRecord.Id)) ||
                !fields.Contains(nameof(SubmissionRecord.Title)) ||
                !fields.Contains(nameof(SubmissionRecord.CreatedUtc)))
            {
                throw new InvalidDataException("Submission record is missing required metadata. Choose an intact record.");
            }

            return document.RootElement.Deserialize<SubmissionRecord>(JsonOptions)
                ?? throw new InvalidDataException("Submission record is empty.");
        }
        catch (JsonException problem)
        {
            throw new InvalidDataException("This submission record is damaged or unsupported. Choose an intact record.", problem);
        }
    }

    private static void ValidateRecord(SubmissionRecord record)
    {
        if (record.SchemaVersion != 1 || !SubmissionIdentifiers.IsGeneratedIdentifier(record.Id) ||
            record.CreatedUtc == default || record.CreatedUtc.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException("Submission record has an unsupported version, identifier or creation timestamp.");
        }

        if (!IsValidField(record.Title) ||
            (record.Employer is not null && !IsValidField(record.Employer)))
        {
            throw new InvalidDataException("Enter a title and optional employer of at most 512 characters without control characters.");
        }
    }

    private static Boolean IsValidField(String? value)
    {
        return !String.IsNullOrWhiteSpace(value) &&
            value.Length <= MaximumFieldLength && !value.Any(Char.IsControl);
    }
}
