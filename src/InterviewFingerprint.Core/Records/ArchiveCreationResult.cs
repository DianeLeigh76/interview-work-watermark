namespace InterviewFingerprint.Records;

/// <summary>Manifest and digest of the successfully published evidence record.</summary>
public sealed record ArchiveCreationResult(Manifest Manifest, String Sha256);
