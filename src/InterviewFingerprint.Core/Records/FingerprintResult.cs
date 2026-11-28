namespace InterviewFingerprint.Records;

public sealed record FingerprintResult(String ExactSha256, String SyntaxSha256, Int32 TokenCount);
