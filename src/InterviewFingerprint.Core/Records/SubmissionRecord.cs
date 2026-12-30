namespace InterviewFingerprint.Records;

/// <summary>Local submission metadata, not proof of authorship or an independently verified timestamp.</summary>
public sealed record SubmissionRecord(
    Int32 SchemaVersion,
    String Id,
    String Title,
    String? Employer,
    DateTimeOffset CreatedUtc);
