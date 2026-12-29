namespace InterviewFingerprint.Classes;

/// <summary>
/// Generates opaque submission identifiers without embedding employer or candidate information.
/// Persist the identifier with the submission before marking any files.
/// </summary>
public static class SubmissionIdentifiers
{
    public static String Create()
    {
        return Guid.NewGuid().ToString("N");
    }

    public static Boolean IsGeneratedIdentifier(String? identifier)
    {
        return identifier is not null
            && Guid.TryParseExact(identifier, "N", out Guid value)
            && value != Guid.Empty
            && String.Equals(identifier, value.ToString("N"), StringComparison.Ordinal);
    }
}
