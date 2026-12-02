using scp_fs_cli.Services;

namespace SCP.StorageFSC.Tests;

public sealed class MultipartCapabilitySelectionTests
{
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

    [Fact]
    public void Selection_RejectsFileBeyondPublishedMultipartCapacity()
    {
        Assert.Throws<ArgumentException>(()=>FileUploadService.CalculateOptimalPartSize(101,1,new MultipartUploadCapabilities(1,10,10,128)));
    }

    [Theory]
    [InlineData(0L,10L,10)]
    [InlineData(10L,1L,10)]
    [InlineData(1L,10L,0)]
    public void Selection_RejectsInvalidCapabilities(long minimum,long maximum,int maxParts)
    {
        Assert.Throws<ArgumentException>(()=>FileUploadService.CalculateOptimalPartSize(100,1,new MultipartUploadCapabilities(minimum,maximum,maxParts,128)));
    }
}
