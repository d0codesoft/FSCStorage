namespace scp.filestorage.Data.Dto
{
    public sealed class UploadMultipartPartRequestDto
    {
        public Guid UploadId { get; set; }
        public int PartNumber { get; set; }
        public Stream Content { get; set; } = Stream.Null;
        internal bool IsHttpTransferControlled { get; set; }
        internal scp.filestorage.Common.StagedFile? TrustedStagedFile { get; set; }
        public long ContentLength { get; set; }
        public string? PartChecksumSha256 { get; set; }
        public string? ContentType { get; set; }
    }
}
