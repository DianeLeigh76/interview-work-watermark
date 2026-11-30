namespace InterviewFingerprint.Records;

public sealed record Manifest(Int32 SchemaVersion, String SubmissionId, DateTimeOffset RecordedUtc, FileRecord[] Files);
