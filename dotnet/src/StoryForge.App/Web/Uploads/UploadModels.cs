namespace StoryForge.App.Web.Uploads;

/// <summary>One stored project file. It never carries an absolute path.</summary>
public sealed record UploadResultDto(
    string ArtifactId,
    string FileName,
    long SizeBytes,
    string ContentType);

/// <summary>The stored bytes of one upload.</summary>
public sealed record UploadFile(byte[] Bytes, string MediaType, string FileName);
