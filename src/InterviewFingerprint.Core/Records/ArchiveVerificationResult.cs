namespace InterviewFingerprint.Records;

/// <summary>Describes file comparisons and whether a supplied manifest digest matched.</summary>
public sealed record ArchiveVerificationResult(
    Manifest Manifest,
    String[] Matching,
    String[] Changed,
    String[] Missing,
    String[] Unexpected,
    Boolean SuppliedDigestMatched)
{
    /// <summary>All recorded files match and no unrecorded files were found.</summary>
    public Boolean AllFilesMatch => Matching.Length == Manifest.Files.Length &&
        Changed.Length == 0 && Missing.Length == 0 && Unexpected.Length == 0;
}
