namespace scp.filestorage.Data.Dto;

public sealed record MultipartCapabilitiesDto(long MinPartSizeBytes, long MaxPartSizeBytes, int MaxParts, long MaxSingleFileBytes);
