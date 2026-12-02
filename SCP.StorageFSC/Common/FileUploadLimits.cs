namespace scp.filestorage.Common;

public static class FileUploadLimits
{
    // Larger files use the bounded streaming multipart upload API.
    public const long SingleFileBytes = 128L * 1024 * 1024;
    public const int MaximumMultipartParts = 10_000;
    public const long FormRequestBytes = SingleFileBytes + 1024 * 1024;
}
