using Shazim.Core;
using Xunit;

namespace Shazim.Tests;

public class AppPathsTests
{
    /// <summary>A fixed value: two launches of a portable Shazim must compute the same key to find each other.</summary>
    [Fact]
    public void Instance_key_is_the_same_in_every_process()
    {
        Assert.Equal("F578E334668DED63", AppPaths.InstanceKey(@"C:\Shazim\Data"));
        Assert.Equal(AppPaths.InstanceKey(@"C:\Shazim\Data"), AppPaths.InstanceKey(@"c:\shazim\data\"));
        Assert.NotEqual(AppPaths.InstanceKey(@"C:\Shazim\Data"), AppPaths.InstanceKey(@"D:\Shazim\Data"));
    }
}
