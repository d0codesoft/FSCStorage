// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises the client's part-size selection using server-advertised byte and part-count limits.
/// </summary>
public sealed class MultipartCapabilitySelectionTests
{
    /// <summary>
    /// Verifies that selection calculates a valid part size from server limits even for very large uploads.
    /// </summary>
    /// <param name="size">File size in bytes.</param>
    /// <param name="threads">Requested number of upload workers.</param>
    /// <param name="minimum">Advertised minimum part size in bytes.</param>
    /// <param name="maximum">Advertised maximum part size in bytes.</param>
    /// <param name="maxParts">Advertised maximum number of parts.</param>
    /// <param name="expected">Expected selected part size in bytes.</param>
    [Theory]
    [InlineData(30000000L, 4, 7000000L, 9000000L, 10000, 7000000L)]
    [InlineData(30000000L, 4, 1L, 2000000L, 10000, 1250000L)]
    [InlineData(100000000L, 4, 1L, 20000000L, 10, 10000000L)]
    [InlineData(long.MaxValue, int.MaxValue, 1L, long.MaxValue, 1, long.MaxValue)]
    public void Selection_UsesAuthoritativeBoundsAndPartCountWithoutOverflow(long size,int threads,long minimum,long maximum,int maxParts,long expected)
    {
        var capabilities=new MultipartUploadCapabilities(minimum,maximum,maxParts,134217728);
        var partSize=FileUploadService.CalculateOptimalPartSize(size,threads,capabilities);
        Assert.Equal(expected,partSize);
        Assert.InRange(partSize,minimum,maximum);
        Assert.True(size/partSize+(size%partSize==0?0:1)<=maxParts);
    }

    /// <summary>
    /// Verifies that selection fails when no valid part size can fit the file within the published part count.
    /// </summary>
    [Fact]
    public void Selection_RejectsFileBeyondPublishedMultipartCapacity()
    {
        Assert.Throws<ArgumentException>(()=>FileUploadService.CalculateOptimalPartSize(101,1,new MultipartUploadCapabilities(1,10,10,128)));
    }

    /// <summary>
    /// Verifies that the client rejects inconsistent multipart limits before computing a part size.
    /// </summary>
    /// <param name="minimum">Advertised minimum part size in bytes.</param>
    /// <param name="maximum">Advertised maximum part size in bytes.</param>
    /// <param name="maxParts">Advertised maximum number of parts.</param>
    [Theory]
    [InlineData(0L,10L,10)]
    [InlineData(10L,1L,10)]
    [InlineData(1L,10L,0)]
    public void Selection_RejectsInvalidCapabilities(long minimum,long maximum,int maxParts)
    {
        Assert.Throws<ArgumentException>(()=>FileUploadService.CalculateOptimalPartSize(100,1,new MultipartUploadCapabilities(minimum,maximum,maxParts,128)));
    }
}
