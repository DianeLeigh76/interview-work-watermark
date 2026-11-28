namespace InterviewFingerprint.Records;

public sealed record ComparisonResult(Boolean SyntaxIdentical, Double Jaccard, Double Containment, Int32 TokenCountA, Int32 TokenCountB);
